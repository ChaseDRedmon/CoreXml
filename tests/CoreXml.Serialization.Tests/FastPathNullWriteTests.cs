using System.Collections.Generic;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
        context.TrySerialize(typeof(T), value, out var bytes).ShouldBeTrue("fast path must engage");
        return bytes!;
    }

    [Test]
    public void RuntimeNullScalarElementWritesNil()
    {
        var instance = new NullWriteModel { S = null! };
        Fast(new NullWriteCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullWriteCtx(), instance)).ShouldBe("<NullWriteModel><A" + Nil + " /><B" + Nil + " /></NullWriteModel>");

        // Control: a non-null value still writes content; the nullable member is unchanged.
        var filled = new NullWriteModel { S = "v", N = null };
        Fast(new NullWriteCtx(), filled).ShouldBe(S.SerializeToUtf8Bytes(filled));
        Encoding.UTF8.GetString(Fast(new NullWriteCtx(), filled)).ShouldBe("<NullWriteModel><A>v</A><B" + Nil + " /></NullWriteModel>");
    }

    [Test]
    public void RuntimeNullNestedMemberWritesNil()
    {
        // An element-bearing nested class (the shape reflection writes a nil element for).
        var instance = new NullNestedModel { N = null! };
        Fast(new NullNestedCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullNestedCtx(), instance)).ShouldBe("<NullNestedModel><Inner" + Nil + " /></NullNestedModel>");

        // Control: a present child still writes its content.
        var present = new NullNestedModel { N = new NullElemLeaf { V = 5 } };
        Fast(new NullNestedCtx(), present).ShouldBe(S.SerializeToUtf8Bytes(present));
    }

    [Test]
    public void RuntimeNullTextOnlyChildWritesNil()
    {
        var instance = new NullTextChildModel { Child = null! };
        Fast(new NullTextChildCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullTextChildCtx(), instance)).ShouldBe("<NullTextChildModel><Inner" + Nil + " /></NullTextChildModel>");

        // Control: a present child with text writes content. (A present child whose text is null rejects
        // on both paths regardless of annotation - pinned by RuntimeNullTextRejects.)
        var present = new NullTextChildModel { Child = new NullWriteLeaf { T = "x" } };
        Fast(new NullTextChildCtx(), present).ShouldBe(S.SerializeToUtf8Bytes(present));
        Encoding.UTF8.GetString(Fast(new NullTextChildCtx(), present)).ShouldBe("<NullTextChildModel><Inner>x</Inner></NullTextChildModel>");
    }

    [Test]
    public void RuntimeNullValueTextChildWritesNil()
    {
        // Nullable value-type text child: null member -> nil element on both paths; a present child with
        // null text writes no content and self-closes on both paths.
        var instance = new NullValueTextParent { Child = null! };
        Fast(new NullValueTextCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullValueTextCtx(), instance)).ShouldBe("<NullValueTextParent><Inner" + Nil + " /></NullValueTextParent>");

        var blank = new NullValueTextParent { Child = new NullValTextLeaf() };
        Fast(new NullValueTextCtx(), blank).ShouldBe(S.SerializeToUtf8Bytes(blank));

        var filled = new NullValueTextParent { Child = new NullValTextLeaf { T = 3 } };
        Fast(new NullValueTextCtx(), filled).ShouldBe(S.SerializeToUtf8Bytes(filled));
    }

    [Test]
    public void RuntimeNullCollectionMemberWritesNil()
    {
        var instance = new NullCollModel { L = null! };
        Fast(new NullCollCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullCollCtx(), instance)).ShouldBe("<NullCollModel><Items" + Nil + " /></NullCollModel>");

        // Controls: an empty collection self-closes and a populated one writes items (existing behavior).
        var empty = new NullCollModel { L = new() };
        Fast(new NullCollCtx(), empty).ShouldBe(S.SerializeToUtf8Bytes(empty));
        var filled = new NullCollModel { L = new List<int> { 1, 2 } };
        Fast(new NullCollCtx(), filled).ShouldBe(S.SerializeToUtf8Bytes(filled));
    }

    [Test]
    public void RuntimeNullAttributeIsOmitted()
    {
        var instance = new NullAttrModel { K = null! };
        Fast(new NullAttrCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullAttrCtx(), instance)).ShouldBe("<NullAttrModel />");

        // Control: a present value still writes the attribute.
        var present = new NullAttrModel { K = "q" };
        Fast(new NullAttrCtx(), present).ShouldBe(S.SerializeToUtf8Bytes(present));
    }

    [Test]
    public void GuardedShapesReadTheMemberGetterExactlyOnce()
    {
        // Issue #362 review: widening the guard must not change getter discipline. Reflection captures a
        // member once; the guarded collection and value-text child shapes cache in locals too. A getter
        // that returned different values per call used to serialize fine through double reads.
        // Separate instances: the reflection pass has its own getter discipline; the count assertion is
        // about the FAST path only.
        var coll = new CountingCollModel();
        Fast(new CountingCollCtx(), coll).ShouldBe(S.SerializeToUtf8Bytes(new CountingCollModel()));
        coll.Gets.ShouldBe(1);

        var vt = new CountingValueTextParent();
        Fast(new CountingValueTextCtx(), vt).ShouldBe(S.SerializeToUtf8Bytes(new CountingValueTextParent()));
        vt.Gets.ShouldBe(1);
    }

    [Test]
    public void RuntimeNullTextRejectsRegardlessOfAnnotation()
    {
        // A runtime-null text member has no unambiguous XML representation; the fast path rejects it for
        // both annotations instead of silently writing an empty element (previously only nullable members
        // rejected). Issue #382 unified the failure contract: the fast generated guard now throws the same
        // XmlProcessingException as reflection with the identical message, so callers catching the library's
        // processing-failure type observe one contract regardless of which writer engaged.
        const string message = "Null text 'T' has no unambiguous XML representation; use an element member.";

        var fastNonNullable = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Fast(new NullTextCtx(), new NullTextModel { T = null! }));
        fastNonNullable.Message.ShouldBe(message);
        var fastNullable = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Fast(new NullOptTextCtx(), new NullOptTextModel { T = null }));
        fastNullable.Message.ShouldBe(message);

        // Oracle: reflection rejects the same shapes with its own exception type and this message.
        var reflectionNonNullable = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(new NullTextModel { T = null! }));
        reflectionNonNullable.Message.ShouldBe(message);
        var reflectionNullable = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(new NullOptTextModel { T = null }));
        reflectionNullable.Message.ShouldBe(message);
    }

    [Test]
    public void ValueMembersAreUnchanged()
    {
        // Control: value-type members never take the guarded shape; Nullable<T> keeps its existing nil.
        var instance = new NullValueModel { I = 5, D = null };
        Fast(new NullValueCtx(), instance).ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(Fast(new NullValueCtx(), instance)).ShouldBe("<NullValueModel><I>5</I><D" + Nil + " /></NullValueModel>");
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