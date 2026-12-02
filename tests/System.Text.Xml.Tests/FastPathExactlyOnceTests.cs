using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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
        // An unknown element makes the fast path fall back. Because values are staged before the object is
        // materialized, the fast path must not construct the object or invoke any setter on fallback.
        var xml = Encoding.UTF8.GetBytes(
            "<ExactlyOnceModel><Value>v</Value><Count>7</Count><Unknown>u</Unknown></ExactlyOnceModel>");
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
