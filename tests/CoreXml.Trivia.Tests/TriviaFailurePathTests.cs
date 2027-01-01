using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Trivia.Tests;

[TestFixture]
public sealed class TriviaFailurePathTests
{
    [Test]
    public void XmlSpanPatcher_ReplaceElement_IsAtomicOnInvalidFragmentAndRootRejection()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><a id=\"1\">old</a><b/></root>");
        XmlTriviaElement a = doc.Root.ElementByLocalName("a")!;
        var patcher = new XmlSpanPatcher(doc);

        // Root replacement rejected with zero edits
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            patcher.ReplaceElement(doc.Root, w => { w.StartElement("root"); w.EndElement(); }));
        patcher.EditCount.ShouldBe(0);

        // Throwing callback leaves patcher clean
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            patcher.ReplaceElement(a, _ => throw new InvalidOperationException("boom")));
        patcher.EditCount.ShouldBe(0);

        // Invalid XML written inside callback leaves patcher clean
        Should.Throw<Exception>(() =>
            patcher.ReplaceElement(a, w => w.WriteRawUtf8("<unclosed>"u8)));
        patcher.EditCount.ShouldBe(0);

        // Valid atomic replacement succeeds and produces exact single replacement
        patcher.ReplaceElement(a, w =>
        {
            w.StartElement("a");
            w.Attribute("id", "2");
            w.Text("new");
            w.EndElement();
        });
        patcher.EditCount.ShouldBe(1);
        patcher.ToXmlString().ShouldBe("<root><a id=\"2\">new</a><b/></root>");
    }
}
