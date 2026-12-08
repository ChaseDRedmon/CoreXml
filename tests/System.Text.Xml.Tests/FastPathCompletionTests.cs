using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class CompletionModel
{
    [XmlElement("A")] public string A { get; set; } = string.Empty;
}

[XmlSerializable(typeof(CompletionModel))]
public partial class CompletionContext : XmlSerializerContext;

/// <summary>The one-pass fast path may only report success after consuming the root close tag. Inter-element
/// text (which reflection rejects as "Unexpected text in an object element") must fall back, not be accepted.</summary>
public sealed class FastPathCompletionTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly CompletionContext Context = new();

    [Fact]
    public void NormalDocument_FastPathHandles()
    {
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A></CompletionModel>");
        object? value;
        Assert.True(Context.TryDeserialize(typeof(CompletionModel), xml, out value),
            "a well-formed document must be handled by the one-pass fast path");
        Assert.Equal("1", ((CompletionModel)value!).A);
    }

    [Fact]
    public void WhitespaceBetweenElements_FastPathHandles()
    {
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A>   </CompletionModel>");
        object? value;
        Assert.True(Context.TryDeserialize(typeof(CompletionModel), xml, out value),
            "whitespace between elements must be handled by the one-pass fast path");
        Assert.Equal("1", ((CompletionModel)value!).A);
    }

    [Fact]
    public void InterElementText_FastPathFallsBack()
    {
        // Reflection throws "Unexpected text in an object element"; the fast path must not accept it.
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A>text</CompletionModel>");
        object? value;
        Assert.False(Context.TryDeserialize(typeof(CompletionModel), xml, out value),
            "inter-element text must fall back to reflection, not be accepted by the fast path");
    }

    [Fact]
    public void InterElementText_FullDeserialize_MatchesReflection()
    {
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A>text</CompletionModel>");
        // Both routes throw the library's own exception type (verified against main's reflection path,
        // which throws XmlProcessingException from Error(reader, ...) for this input).
        var reflection = Assert.Throws<XmlProcessingException>(() => S.Deserialize<CompletionModel>(new MemoryStream(xml), Options));
        Assert.Contains("Unexpected text in an object element", reflection.Message);
        var fast = Assert.Throws<XmlProcessingException>(() => S.Deserialize<CompletionModel>(xml, Context));
        Assert.Contains("Unexpected text in an object element", fast.Message);
    }
}
