using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

// Tracks constructor and setter invocations to verify exactly-once semantics on both the fast path
// and the reflection fallback (issue #296).
public static class ExactlyOnceTracker
{
    public static int Ctor;
    public static int Set;
}

public class ExactlyOnceModel
{
    private string? _value;
    private int _count;
    public ExactlyOnceModel() => ExactlyOnceTracker.Ctor++;
    [XmlElement("Value")] public string? Value
    {
        get => _value;
        set
        {
            _value = value;
            ExactlyOnceTracker.Set++;
        }
    }
    [XmlElement("Count")] public int Count
    {
        get => _count;
        set
        {
            _count = value;
            ExactlyOnceTracker.Set++;
        }
    }
}

[XmlSerializable(typeof(ExactlyOnceModel))]
public partial class ExactlyOnceContext : XmlSerializerContext;

public static class CallbackTracker
{
    public static int OnDeserialized;
}

// The fast path rejects callback models, so they fall back to reflection, which invokes the callback once.
public class CallbackModel : IXmlOnDeserialized
{
    [XmlElement("Value")] public string? Value { get; set; }
    public void OnDeserialized() => CallbackTracker.OnDeserialized++;
}

[XmlSerializable(typeof(CallbackModel))]
public partial class CallbackContext : XmlSerializerContext;

public static class NestedTracker
{
    public static int Ctor;
    public static int Set;
}

public class NestedInner
{
    private string? _name;
    public NestedInner() => NestedTracker.Ctor++;
    [XmlElement("Name")] public string? Name
    {
        get => _name;
        set
        {
            _name = value;
            NestedTracker.Set++;
        }
    }
}

public class NestedOuter
{
    [XmlElement("Inner")] public NestedInner? Inner { get; set; }
    [XmlElement("Value")] public int Value { get; set; }
}

[XmlSerializable(typeof(NestedOuter))]
public partial class NestedContext : XmlSerializerContext;

public class CollOuter
{
    [XmlElement("Items")] public List<NestedInner>? Items { get; set; }
    [XmlElement("Value")] public int Value { get; set; }
}

[XmlSerializable(typeof(CollOuter))]
public partial class CollContext : XmlSerializerContext;

public static class OrderTracker
{
    public static List<string> Ops = new();
    public static void Reset() => Ops.Clear();
    public static int Count(string op)
    {
        int n = 0;
        foreach (var o in Ops) if (string.Equals(o, op, StringComparison.Ordinal)) n++;
        return n;
    }
}

public class OrderInner
{
    private string? _name;
    public OrderInner() => OrderTracker.Ops.Add("inner.ctor");
    [XmlElement("Name")] public string? Name
    {
        get => _name;
        set
        {
            _name = value;
            OrderTracker.Ops.Add("inner.name");
        }
    }
}

public class OrderOuter
{
    private int _value;
    private OrderInner? _inner;
    public OrderOuter() => OrderTracker.Ops.Add("outer.ctor");
    [XmlElement("Inner")] public OrderInner? Inner
    {
        get => _inner;
        set
        {
            _inner = value;
            OrderTracker.Ops.Add("outer.inner");
        }
    }
    [XmlElement("Value")] public int Value
    {
        get => _value;
        set
        {
            _value = value;
            OrderTracker.Ops.Add("outer.value");
        }
    }
}

[XmlSerializable(typeof(OrderOuter))]
public partial class OrderContext : XmlSerializerContext;

public sealed class FastPathExactlyOnceTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly ExactlyOnceContext Context = new();

    [Fact]
    public void Success_FastPath_ConstructorAndSettersExactlyOnce()
    {
        var model = new ExactlyOnceModel { Value = "v", Count = 7 };
        var xml = S.SerializeToUtf8Bytes(model, Options);
        // Dispatch: the fast path handles this model.
        Assert.True(Context.TryDeserialize(typeof(ExactlyOnceModel), xml, out _));
        ExactlyOnceTracker.Ctor = 0;
        ExactlyOnceTracker.Set = 0;
        var fast = S.Deserialize<ExactlyOnceModel>(xml, Context)!;
        Assert.Equal(1, ExactlyOnceTracker.Ctor);
        Assert.Equal(2, ExactlyOnceTracker.Set); // Value + Count, each once
        Assert.Equal("v", fast.Value);
        Assert.Equal(7, fast.Count);
    }

    [Fact]
    public void Fallback_FastPath_DoesNotInvokeConstructorOrSetters()
    {
        // An attribute on a scalar element makes the fast path fall back after staging earlier siblings. Because
        // values are staged before the object is materialized, the fast path must not construct the object or invoke
        // any setter on fallback.
        var xml = Encoding.UTF8.GetBytes(
            "<ExactlyOnceModel><Value>v</Value><Count xml:lang=\"en\">7</Count></ExactlyOnceModel>");
        ExactlyOnceTracker.Ctor = 0;
        ExactlyOnceTracker.Set = 0;
        bool handled = Context.TryDeserialize(typeof(ExactlyOnceModel), xml, out var _);
        Assert.False(handled);
        Assert.Equal(0, ExactlyOnceTracker.Ctor);
        Assert.Equal(0, ExactlyOnceTracker.Set);
    }

    [Fact]
    public void Fallback_FullDeserialize_StillExactlyOnce()
    {
        // Across the full deserialize call (fast path staging + reflection fallback), the constructor and each
        // setter run exactly once: side effects are not repeated by the fallback.
        var xml = Encoding.UTF8.GetBytes(
            "<ExactlyOnceModel><Value>v</Value><Count>7</Count><Unknown>u</Unknown></ExactlyOnceModel>");
        ExactlyOnceTracker.Ctor = 0;
        ExactlyOnceTracker.Set = 0;
        var fast = S.Deserialize<ExactlyOnceModel>(xml, Context)!;
        Assert.Equal(1, ExactlyOnceTracker.Ctor);
        Assert.Equal(2, ExactlyOnceTracker.Set);
        Assert.Equal("v", fast.Value);
        Assert.Equal(7, fast.Count);
    }

    [Fact]
    public void Fallback_Result_MatchesReflection()
    {
        // The fallback result is byte-for-byte equivalent to what reflection produces for the same document.
        var xml = Encoding.UTF8.GetBytes(
            "<ExactlyOnceModel><Value>v</Value><Count>7</Count><Unknown>u</Unknown></ExactlyOnceModel>");
        var fast = S.Deserialize<ExactlyOnceModel>(xml, Context)!;
        var reflection = S.Deserialize<ExactlyOnceModel>(new System.IO.MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Value, fast.Value);
        Assert.Equal(reflection.Count, fast.Count);
    }

    [Fact]
    public void Fallback_NestedObject_NotConstructedUntilCommit()
    {
        // A nested object that is itself valid must not be constructed by the fast path before the document is
        // known to be fully valid. With an unknown trailing element the whole read falls back, so the nested
        // object's constructor and setter should run exactly once (by reflection only).
        var xml = Encoding.UTF8.GetBytes(
            "<NestedOuter><Inner><Name>hi</Name></Inner><Value>5</Value><Bogus/></NestedOuter>");
        NestedTracker.Ctor = 0;
        NestedTracker.Set = 0;
        var result = S.Deserialize<NestedOuter>(xml, new NestedContext())!;
        Assert.Equal(1, NestedTracker.Ctor); // reflection only
        Assert.Equal(1, NestedTracker.Set);  // Inner.Name, reflection only
        Assert.Equal("hi", result.Inner!.Name);
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public void Success_NestedObject_ConstructorAndSettersExactlyOnce()
    {
        // On the success path the nested object is constructed and its setter invoked exactly once, matching
        // reflection. The staged pending value is materialized only when the read reaches the closing tag.
        var xml = Encoding.UTF8.GetBytes("<NestedOuter><Inner><Name>hi</Name></Inner><Value>5</Value></NestedOuter>");
        Assert.True(new NestedContext().TryDeserialize(typeof(NestedOuter), xml, out _));
        NestedTracker.Ctor = 0;
        NestedTracker.Set = 0;
        var result = S.Deserialize<NestedOuter>(xml, new NestedContext())!;
        Assert.Equal(1, NestedTracker.Ctor);
        Assert.Equal(1, NestedTracker.Set);
        Assert.Equal("hi", result.Inner!.Name);
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public void Fallback_CollectionItems_NotConstructedUntilCommit()
    {
        // Collection items that are individually valid must not be constructed by the fast path before the
        // document is known to be fully valid. With an unknown trailing element the whole read falls back,
        // so each item's constructor should run exactly once (by reflection only).
        var xml = Encoding.UTF8.GetBytes(
            "<CollOuter><Items><Item><Name>hi</Name></Item><Item><Name>yo</Name></Item></Items><Value>5</Value><Bogus/></CollOuter>");
        // Confirm the model is fast-path eligible (a valid document is handled by the fast path).
        Assert.True(new CollContext().TryDeserialize(typeof(CollOuter),
            Encoding.UTF8.GetBytes("<CollOuter><Items><Item><Name>hi</Name></Item></Items><Value>5</Value></CollOuter>"), out _));
        NestedTracker.Ctor = 0;
        NestedTracker.Set = 0;
        var result = S.Deserialize<CollOuter>(xml, new CollContext())!;
        Assert.Equal(2, NestedTracker.Ctor); // reflection only (two items)
        Assert.Equal(2, NestedTracker.Set);
        Assert.Equal(2, result.Items!.Count);
        Assert.Equal("hi", result.Items![0].Name);
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public void Materialize_NestedObject_FullyConstructedBeforeAssignment()
    {
        // On the success path the nested object must be fully constructed (constructor and its own setters)
        // before it is assigned to the parent, and each property setter runs exactly once. The whole graph is
        // materialized only after the read reaches the document's closing tag.
        var xml = Encoding.UTF8.GetBytes("<OrderOuter><Inner><Name>hi</Name></Inner><Value>5</Value></OrderOuter>");
        Assert.True(new OrderContext().TryDeserialize(typeof(OrderOuter), xml, out _));
        OrderTracker.Reset();
        var result = S.Deserialize<OrderOuter>(xml, new OrderContext())!;
        Assert.Equal("hi", result.Inner!.Name);
        Assert.Equal(5, result.Value);
        // Root constructor is the first operation.
        Assert.Equal("outer.ctor", OrderTracker.Ops[0]);
        // Nested object fully constructed before it is assigned to the parent.
        int innerCtor = OrderTracker.Ops.IndexOf("inner.ctor");
        int innerName = OrderTracker.Ops.IndexOf("inner.name");
        int outerInner = OrderTracker.Ops.IndexOf("outer.inner");
        Assert.True(innerCtor >= 0 && innerName >= 0 && outerInner >= 0,
            "expected nested operations, got: " + string.Join(",", OrderTracker.Ops));
        Assert.True(innerCtor < innerName, "inner ctor must precede inner name setter: " + string.Join(",", OrderTracker.Ops));
        Assert.True(outerInner > innerName, "parent assignment must happen after nested object is fully constructed: " + string.Join(",", OrderTracker.Ops));
        // Each setter exactly once.
        Assert.Equal(1, OrderTracker.Count("outer.value"));
        Assert.Equal(1, OrderTracker.Count("inner.name"));
        Assert.Equal(1, OrderTracker.Count("outer.inner"));
    }

    [Fact]
    public void Materialize_CommitOnlyAtDocumentLevel()
    {
        // Document-level commit: a document that is valid everywhere except an attributed trailing scalar element declines
        // and must not construct any object (root or nested) via the fast path; only reflection materializes the result.
        var xml = Encoding.UTF8.GetBytes("<OrderOuter><Inner><Name>hi</Name></Inner><Value xml:lang=\"en\">5</Value></OrderOuter>");
        OrderTracker.Reset();
        Assert.False(new OrderContext().TryDeserialize(typeof(OrderOuter), xml, out _));
        Assert.Empty(OrderTracker.Ops);
        var result = S.Deserialize<OrderOuter>(xml, new OrderContext())!;
        Assert.Equal("outer.ctor", OrderTracker.Ops[0]);
        Assert.Equal(1, OrderTracker.Count("outer.value"));
        Assert.Equal(1, OrderTracker.Count("inner.name"));
        Assert.Equal(1, OrderTracker.Count("outer.inner"));
        Assert.Equal("hi", result.Inner!.Name);
        Assert.Equal(5, result.Value);

        // Both unprefixed (#450) and prefixed (#1204) unknown siblings are skipped on the fast path with the same exactly-once commit order.
        foreach (string unknownSibling in new[] { "<Bogus/>", "<p:Bogus xmlns:p=\"urn:u\"/>" })
        {
            var fastXml = Encoding.UTF8.GetBytes("<OrderOuter><Inner><Name>hi</Name></Inner><Value>5</Value>" + unknownSibling + "</OrderOuter>");
            OrderTracker.Reset();
            Assert.True(new OrderContext().TryDeserialize(typeof(OrderOuter), fastXml, out var fastObj));
            var fast = Assert.IsType<OrderOuter>(fastObj);
            Assert.Equal("outer.ctor", OrderTracker.Ops[0]);
            Assert.Equal(1, OrderTracker.Count("outer.value"));
            Assert.Equal(1, OrderTracker.Count("inner.name"));
            Assert.Equal(1, OrderTracker.Count("outer.inner"));
            Assert.Equal("hi", fast.Inner!.Name);
            Assert.Equal(5, fast.Value);
        }
    }

    [Fact]
    public void CallbackModel_FallsBackAndInvokesCallbackExactlyOnce()
    {
        var xml = Encoding.UTF8.GetBytes("<CallbackModel><Value>v</Value></CallbackModel>");
        // The fast path rejects callback models, so it neither invokes the callback nor constructs the object.
        CallbackTracker.OnDeserialized = 0;
        Assert.False(new CallbackContext().TryDeserialize(typeof(CallbackModel), xml, out var _));
        Assert.Equal(0, CallbackTracker.OnDeserialized);
        // The full deserialize call falls back to reflection, which invokes the callback exactly once.
        CallbackTracker.OnDeserialized = 0;
        var fast = S.Deserialize<CallbackModel>(xml, new CallbackContext())!;
        Assert.Equal(1, CallbackTracker.OnDeserialized);
        Assert.Equal("v", fast.Value);
    }
}
