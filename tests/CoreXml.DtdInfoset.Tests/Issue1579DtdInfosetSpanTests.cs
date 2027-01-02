using System.Text;
using CoreXml.Dom;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.DtdInfoset.Tests;

[TestFixture]
public sealed class Issue1579DtdInfosetSpanTests
{
    [Test]
    public void ParseSpan_WithoutPrologScan_MatchesStringParseWithDefaultsAndEntities()
    {
        const string xml = """
            <!DOCTYPE doc [
              <!ENTITY greet "Hello World">
              <!ATTLIST doc role CDATA "default-role" version CDATA #FIXED "1.0">
            ]>
            <doc><msg>&greet;</msg></doc>
            """;
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        byte[] snapshot = utf8.ToArray();

        var options = new DtdInfosetOptions { AllowInternalSubset = true };

        using DtdInfosetDocument fromSpan = DtdInfosetReader.Parse(utf8.AsSpan(), options);
        using DtdInfosetDocument fromString = DtdInfosetReader.Parse(xml, options);

        fromSpan.Utf8Bytes.Span.SequenceEqual(fromString.Utf8Bytes.Span).ShouldBeTrue();
        XmlElementView root = fromSpan.Document.RootElement;
        root.GetAttribute("role").ShouldBe("default-role");
        root.GetAttribute("version").ShouldBe("1.0");
        fromSpan.DefaultedAttributes.Count.ShouldBe(2);
        Encoding.UTF8.GetString(fromSpan.Utf8Bytes.Span).ShouldContain("Hello World");
        utf8.ShouldBe(snapshot);
    }

    [Test]
    public void ParseSpan_WithPrologScan_NamedEntitiesAndDisallowedInternalSubset_MatchesStringParse()
    {
        const string xml = "<doc><label>&nbsp;&mdash;ok</label></doc>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            NamedEntityTable = DtdNamedEntityTable.Create(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["nbsp"] = "\u00A0",
                ["mdash"] = "\u2014",
            }),
        };

        using DtdInfosetDocument fromSpan = DtdInfosetReader.Parse(utf8.AsSpan(), options);
        using DtdInfosetDocument fromString = DtdInfosetReader.Parse(xml, options);

        fromSpan.Utf8Bytes.Span.SequenceEqual(fromString.Utf8Bytes.Span).ShouldBeTrue();
        Encoding.UTF8.GetString(fromSpan.Utf8Bytes.Span).ShouldContain("\u00A0\u2014ok");
    }

    [Test]
    public void ParseSpan_EmptyInput_ThrowsXmlProcessingException()
    {
        var options = new DtdInfosetOptions { AllowInternalSubset = true };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(ReadOnlySpan<byte>.Empty, options));
    }
}
