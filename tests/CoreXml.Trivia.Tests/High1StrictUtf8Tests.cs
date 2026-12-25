using CoreXml.Trivia;
using Xunit;

namespace CoreXml.Trivia.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void XmlTriviaElement_LookupMethodsWithUnpairedSurrogate_NeverMatchUfffd()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(
            "<root xmlns:p\uFFFD=\"urn:test\" a\uFFFD=\"hit\"><c\uFFFD>1</c\uFFFD><p\uFFFD:d\uFFFD>2</p\uFFFD:d\uFFFD></root>");

        XmlTriviaElement root = doc.Root;

        // Real U+FFFD matches
        Assert.Equal("hit", root.GetAttribute("a\uFFFD")?.DecodedValue);
        Assert.Equal("urn:test", root.LookupNamespace("p\uFFFD"));
        Assert.NotNull(root.Element("c\uFFFD"));
        Assert.Single(root.Elements("c\uFFFD"));
        Assert.NotNull(root.ElementByLocalName("d\uFFFD"));
        Assert.Single(root.Descendants("c\uFFFD"));

        // Unpaired surrogate MUST NOT silently become U+FFFD and falsely match
        Assert.Null(root.GetAttribute("a\uD800"));
        Assert.Equal(string.Empty, root.LookupNamespace("p\uD800"));
        Assert.Null(root.Element("c\uD800"));
        Assert.Empty(root.Elements("c\uDC00"));
        Assert.Null(root.ElementByLocalName("d\uD800"));
        Assert.Empty(root.Descendants("c\uD800"));
    }
}
