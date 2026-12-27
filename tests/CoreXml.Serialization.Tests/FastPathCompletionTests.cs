using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
    public void NormalDocument_FastPathHandles()
    {
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A></CompletionModel>");
        object? value;
        Context.TryDeserialize(typeof(CompletionModel), xml, out value).ShouldBeTrue(            "a well-formed document must be handled by the one-pass fast path");
        ((CompletionModel)value!).A.ShouldBe("1");
    }

    [Test]
    public void WhitespaceBetweenElements_FastPathHandles()
    {
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A>   </CompletionModel>");
        object? value;
        Context.TryDeserialize(typeof(CompletionModel), xml, out value).ShouldBeTrue(            "whitespace between elements must be handled by the one-pass fast path");
        ((CompletionModel)value!).A.ShouldBe("1");
    }

    [Test]
    public void InterElementText_FastPathFallsBack()
    {
        // Reflection throws "Unexpected text in an object element"; the fast path must not accept it.
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A>text</CompletionModel>");
        object? value;
        Context.TryDeserialize(typeof(CompletionModel), xml, out value).ShouldBeFalse(            "inter-element text must fall back to reflection, not be accepted by the fast path");
    }

    [Test]
    public void InterElementText_FullDeserialize_MatchesReflection()
    {
        var xml = Encoding.UTF8.GetBytes("<CompletionModel><A>1</A>text</CompletionModel>");
        // Both routes throw the library's own exception type (verified against main's reflection path,
        // which throws XmlProcessingException from Error(reader, ...) for this input).
        var reflection = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CompletionModel>(new MemoryStream(xml), Options));
        reflection.Message.ShouldContain("Unexpected text in an object element",Shouldly.Case.Sensitive);
        var fast = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CompletionModel>(xml, Context));
        fast.Message.ShouldContain("Unexpected text in an object element",Shouldly.Case.Sensitive);
    }
}
