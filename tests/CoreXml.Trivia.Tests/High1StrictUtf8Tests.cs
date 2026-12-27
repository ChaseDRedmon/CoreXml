using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Trivia.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void XmlTriviaElement_LookupMethodsWithUnpairedSurrogate_NeverMatchUfffd()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(
            "<root xmlns:p\uFFFD=\"urn:test\" a\uFFFD=\"hit\"><c\uFFFD>1</c\uFFFD><p\uFFFD:d\uFFFD>2</p\uFFFD:d\uFFFD></root>");

        XmlTriviaElement root = doc.Root;

        // Real U+FFFD matches
        (root.GetAttribute("a\uFFFD")?.DecodedValue).ShouldBe("hit");
        root.LookupNamespace("p\uFFFD").ShouldBe("urn:test");
        root.Element("c\uFFFD").ShouldNotBeNull();
        root.Elements("c\uFFFD").ShouldHaveSingleItem();
        root.ElementByLocalName("d\uFFFD").ShouldNotBeNull();
        root.Descendants("c\uFFFD").ShouldHaveSingleItem();

        // Unpaired surrogate MUST NOT silently become U+FFFD and falsely match
        root.GetAttribute("a\uD800").ShouldBeNull();
        root.LookupNamespace("p\uD800").ShouldBe(string.Empty);
        root.Element("c\uD800").ShouldBeNull();
        root.Elements("c\uDC00").ShouldBeEmpty();
        root.ElementByLocalName("d\uD800").ShouldBeNull();
        root.Descendants("c\uD800").ShouldBeEmpty();
    }
}
