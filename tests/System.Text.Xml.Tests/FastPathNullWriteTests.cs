using System.Collections.Generic;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Issue #362: the one-pass writer must decide a member's null representation from the runtime value,
// not its compile-time NRT annotation. A non-nullable reference that is null at runtime used to be
// written as empty content (scalars), crash with an unhandled NullReferenceException (nested models and
// collections) or emit K="" (attributes); reflection writes xsi:nil / omits the attribute instead.
// Each fact pins fast-path ENGAGEMENT via TrySerialize (the context overload falls back to reflection
// when generation declines, which would hide a regression), asserts fast bytes equal the reflection
// writer's bytes for the same instance, and adds a literal pin so both sides cannot drift together.
public sealed class FastPathNullWriteTests
{
    private const string Nil = " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    private static byte[] Fast<T>(XmlSerializerContext context, T value)
    {
        Assert.True(context.TrySerialize(typeof(T), value, out var bytes), "fast path must engage");
        return bytes!;
    }

    [Fact]
    public void RuntimeNullScalarElementWritesNil()
    {
        var instance = new NullWriteModel { S = null! };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullWriteCtx(), instance));
        Assert.Equal("<NullWriteModel><A" + Nil + " /><B" + Nil + " /></NullWriteModel>",
            Encoding.UTF8.GetString(Fast(new NullWriteCtx(), instance)));

        // Control: a non-null value still writes content; the nullable member is unchanged.
        var filled = new NullWriteModel { S = "v", N = null };
        Assert.Equal(S.SerializeToUtf8Bytes(filled), Fast(new NullWriteCtx(), filled));
        Assert.Equal("<NullWriteModel><A>v</A><B" + Nil + " /></NullWriteModel>",
            Encoding.UTF8.GetString(Fast(new NullWriteCtx(), filled)));
    }

    [Fact]
    public void RuntimeNullNestedMemberWritesNil()
    {
        // An element-bearing nested class (the shape reflection writes a nil element for).
        var instance = new NullNestedModel { N = null! };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullNestedCtx(), instance));
        Assert.Equal("<NullNestedModel><Inner" + Nil + " /></NullNestedModel>",
            Encoding.UTF8.GetString(Fast(new NullNestedCtx(), instance)));

        // Control: a present child still writes its content.
        var present = new NullNestedModel { N = new NullElemLeaf { V = 5 } };
        Assert.Equal(S.SerializeToUtf8Bytes(present), Fast(new NullNestedCtx(), present));
    }

    [Fact]
    public void RuntimeNullTextOnlyChildWritesNil()
    {
        var instance = new NullTextChildModel { Child = null! };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullTextChildCtx(), instance));
        Assert.Equal("<NullTextChildModel><Inner" + Nil + " /></NullTextChildModel>",
            Encoding.UTF8.GetString(Fast(new NullTextChildCtx(), instance)));

        // Control: a present child with text writes content. (A present child whose text is null rejects
        // on both paths regardless of annotation - pinned by RuntimeNullTextRejects.)
        var present = new NullTextChildModel { Child = new NullWriteLeaf { T = "x" } };
        Assert.Equal(S.SerializeToUtf8Bytes(present), Fast(new NullTextChildCtx(), present));
        Assert.Equal("<NullTextChildModel><Inner>x</Inner></NullTextChildModel>",
            Encoding.UTF8.GetString(Fast(new NullTextChildCtx(), present)));
    }

    [Fact]
    public void RuntimeNullValueTextChildWritesNil()
    {
        // Nullable value-type text child: null member -> nil element on both paths; a present child with
        // null text writes no content and self-closes on both paths.
        var instance = new NullValueTextParent { Child = null! };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullValueTextCtx(), instance));
        Assert.Equal("<NullValueTextParent><Inner" + Nil + " /></NullValueTextParent>",
            Encoding.UTF8.GetString(Fast(new NullValueTextCtx(), instance)));

        var blank = new NullValueTextParent { Child = new NullValTextLeaf() };
        Assert.Equal(S.SerializeToUtf8Bytes(blank), Fast(new NullValueTextCtx(), blank));

        var filled = new NullValueTextParent { Child = new NullValTextLeaf { T = 3 } };
        Assert.Equal(S.SerializeToUtf8Bytes(filled), Fast(new NullValueTextCtx(), filled));
    }

    [Fact]
    public void RuntimeNullCollectionMemberWritesNil()
    {
        var instance = new NullCollModel { L = null! };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullCollCtx(), instance));
        Assert.Equal("<NullCollModel><Items" + Nil + " /></NullCollModel>",
            Encoding.UTF8.GetString(Fast(new NullCollCtx(), instance)));

        // Controls: an empty collection self-closes and a populated one writes items (existing behavior).
        var empty = new NullCollModel { L = new() };
        Assert.Equal(S.SerializeToUtf8Bytes(empty), Fast(new NullCollCtx(), empty));
        var filled = new NullCollModel { L = new List<int> { 1, 2 } };
        Assert.Equal(S.SerializeToUtf8Bytes(filled), Fast(new NullCollCtx(), filled));
    }

    [Fact]
    public void RuntimeNullAttributeIsOmitted()
    {
        var instance = new NullAttrModel { K = null! };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullAttrCtx(), instance));
        Assert.Equal("<NullAttrModel />", Encoding.UTF8.GetString(Fast(new NullAttrCtx(), instance)));

        // Control: a present value still writes the attribute.
        var present = new NullAttrModel { K = "q" };
        Assert.Equal(S.SerializeToUtf8Bytes(present), Fast(new NullAttrCtx(), present));
    }

    [Fact]
    public void GuardedShapesReadTheMemberGetterExactlyOnce()
    {
        // Issue #362 review: widening the guard must not change getter discipline. Reflection captures a
        // member once; the guarded collection and value-text child shapes cache in locals too. A getter
        // that returned different values per call used to serialize fine through double reads.
        // Separate instances: the reflection pass has its own getter discipline; the count assertion is
        // about the FAST path only.
        var coll = new CountingCollModel();
        Assert.Equal(S.SerializeToUtf8Bytes(new CountingCollModel()), Fast(new CountingCollCtx(), coll));
        Assert.Equal(1, coll.Gets);

        var vt = new CountingValueTextParent();
        Assert.Equal(S.SerializeToUtf8Bytes(new CountingValueTextParent()), Fast(new CountingValueTextCtx(), vt));
        Assert.Equal(1, vt.Gets);
    }

    [Fact]
    public void RuntimeNullTextRejectsRegardlessOfAnnotation()
    {
        // A runtime-null text member has no unambiguous XML representation; the fast path rejects it for
        // both annotations instead of silently writing an empty element (previously only nullable members
        // rejected). Issue #382 unified the failure contract: the fast generated guard now throws the same
        // XmlProcessingException as reflection with the identical message, so callers catching the library's
        // processing-failure type observe one contract regardless of which writer engaged.
        const string message = "Null text 'T' has no unambiguous XML representation; use an element member.";

        var fastNonNullable = Assert.Throws<XmlProcessingException>(() => Fast(new NullTextCtx(), new NullTextModel { T = null! }));
        Assert.Equal(message, fastNonNullable.Message);
        var fastNullable = Assert.Throws<XmlProcessingException>(() => Fast(new NullOptTextCtx(), new NullOptTextModel { T = null }));
        Assert.Equal(message, fastNullable.Message);

        // Oracle: reflection rejects the same shapes with its own exception type and this message.
        var reflectionNonNullable = Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(new NullTextModel { T = null! }));
        Assert.Equal(message, reflectionNonNullable.Message);
        var reflectionNullable = Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(new NullOptTextModel { T = null }));
        Assert.Equal(message, reflectionNullable.Message);
    }

    [Fact]
    public void ValueMembersAreUnchanged()
    {
        // Control: value-type members never take the guarded shape; Nullable<T> keeps its existing nil.
        var instance = new NullValueModel { I = 5, D = null };
        Assert.Equal(S.SerializeToUtf8Bytes(instance), Fast(new NullValueCtx(), instance));
        Assert.Equal("<NullValueModel><I>5</I><D" + Nil + " /></NullValueModel>",
            Encoding.UTF8.GetString(Fast(new NullValueCtx(), instance)));
    }
}

public class NullWriteModel
{
    [XmlElement("A")] public string S { get; set; } = "";
    [XmlElement("B")] public string? N { get; set; }
}

[XmlSerializable(typeof(NullWriteModel))]
public partial class NullWriteCtx : XmlSerializerContext;

public class NullElemLeaf
{
    [XmlElement("V")] public int V { get; set; }
}

public class NullNestedModel
{
    [XmlElement("Inner")] public NullElemLeaf N { get; set; } = new();
}

[XmlSerializable(typeof(NullNestedModel))]
public partial class NullNestedCtx : XmlSerializerContext;

public class NullWriteLeaf
{
    [XmlText] public string? T { get; set; }
}

public class NullTextChildModel
{
    [XmlElement("Inner")] public NullWriteLeaf Child { get; set; } = new();
}

[XmlSerializable(typeof(NullTextChildModel))]
public partial class NullTextChildCtx : XmlSerializerContext;

public class NullValTextLeaf
{
    [XmlText] public int? T { get; set; }
}

public class NullValueTextParent
{
    [XmlElement("Inner")] public NullValTextLeaf Child { get; set; } = new();
}

[XmlSerializable(typeof(NullValueTextParent))]
public partial class NullValueTextCtx : XmlSerializerContext;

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

public class CountingCollModel
{
    private List<int> _items = new() { 1, 2 };
    public int Gets;

    [XmlElement("Items")]
    public List<int> Items
    {
        get { Gets++; return _items; }
        set { Gets++; _items = value; }
    }
}

[XmlSerializable(typeof(CountingCollModel))]
public partial class CountingCollCtx : XmlSerializerContext;

public class CountingValueTextParent
{
    private NullValTextLeaf _child = new() { T = 3 };
    public int Gets;

    [XmlElement("Inner")]
    public NullValTextLeaf Child
    {
        get { Gets++; return _child; }
        set { Gets++; _child = value!; }
    }
}

[XmlSerializable(typeof(CountingValueTextParent))]
public partial class CountingValueTextCtx : XmlSerializerContext;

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
    [XmlElement("D")] public int? D { get; set; }
}

[XmlSerializable(typeof(NullValueModel))]
public partial class NullValueCtx : XmlSerializerContext;