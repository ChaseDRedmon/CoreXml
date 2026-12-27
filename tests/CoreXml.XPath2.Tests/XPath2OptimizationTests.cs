using System.Text;
using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath2.Tests;

public sealed class XPath2OptimizationTests
{
    private static readonly XmlNamespaceContext s_ns = new XmlNamespaceContext()
        .AddNamespace("inv", "urn:test:inv");

    [Test]
    public void Lexer_and_parser_handle_escaped_literals_eqnames_numbers_and_keywords()
    {
        using XmlDocument doc = XmlDocument.Parse(
            """<inv:root xmlns:inv="urn:test:inv"><inv:item id="1">a'b</inv:item><inv:item id="2">c"d</inv:item></inv:root>"""u8);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);

        XmlXPath2Expression.Compile("'a''b'").EvaluateString(xdoc.RootNode).ShouldBe("a'b");
        XmlXPath2Expression.Compile("\"c\"\"d\"").EvaluateString(xdoc.RootNode).ShouldBe("c\"d");
        XmlXPath2Expression.Compile("''''").EvaluateString(xdoc.RootNode).ShouldBe("'");
        XmlXPath2Expression.Compile("'a''''b'").EvaluateString(xdoc.RootNode).ShouldBe("a''b");
        XmlXPath2Expression.Compile("'''x'''").EvaluateString(xdoc.RootNode).ShouldBe("'x'");
        XmlXPath2Expression.Compile("''").EvaluateString(xdoc.RootNode).ShouldBe(string.Empty);
        XmlXPath2Expression.Compile("\"\"").EvaluateString(xdoc.RootNode).ShouldBe(string.Empty);

        XmlXPath2Expression.Compile("count(//Q{urn:test:inv}item)").Evaluate(xdoc.RootNode)[0].AsInteger().ShouldBe(2L);
        XmlXPath2Expression.Compile("count(//Q{urn:test:inv}*)").Evaluate(xdoc.RootNode)[0].AsInteger().ShouldBe(3L);
        XmlXPath2Expression.Compile("count(//Q{urn:test:inv}root)").Evaluate(xdoc.RootNode)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(//Q{}root)").Evaluate(xdoc.RootNode)[0].AsInteger().ShouldBe(0L);

        XmlXPath2Expression.Compile("42").Evaluate(xdoc.RootNode)[0].AsInteger().ShouldBe(42L);
        XmlXPath2Expression.Compile("12.5").EvaluateDecimal(xdoc.RootNode).ShouldBe(12.5m);
        XmlXPath2Expression.Compile("1.5e2").Evaluate(xdoc.RootNode)[0].AsDouble().ShouldBe(1.5e2);

        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("999999999999999999999999999999999999"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("//inv :item", s_ns));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("//inv: item", s_ns));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("123 cast as xs:nonExistent"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("123 cast as unknown:int"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("//bogus:item", s_ns));

        // Keyword used as an element name works cleanly via span comparisons.
        using XmlDocument kwDoc = XmlDocument.Parse("<and><for>ok</for></and>"u8);
        XmlXPath2Expression.Compile("/and/for").EvaluateString(XmlXPathDocument.Create(kwDoc).RootNode).ShouldBe("ok");
    }

    [Test]
    public void NormalizedString_cast_uses_XmlWhitespace_Replace()
    {
        using XmlDocument doc = XmlDocument.Parse("<r/>"u8);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);

        string replaced = XmlXPath2Expression.Compile("xs:normalizedString('a\tb\rc\nd')").EvaluateString(xdoc.RootNode);
        replaced.ShouldBe("a b c d");

        string unchanged = XmlXPath2Expression.Compile("xs:normalizedString('plain text')").EvaluateString(xdoc.RootNode);
        unchanged.ShouldBe("plain text");
    }

    [Test]
    public void Multi_predicate_nested_reverse_axis_and_fused_paths_preserve_exact_semantics()
    {
        using XmlDocument doc = XmlDocument.Parse("""
            <inv:root xmlns:inv="urn:test:inv">
              <inv:group id="g1">
                <inv:line id="1" amt="5"/>
                <inv:line id="2" amt="20"/>
                <inv:line id="3" amt="30"/>
                <inv:line id="4" amt="40"/>
              </inv:group>
              <inv:group id="g2">
                <inv:line id="5" amt="15"/>
                <inv:line id="6" amt="25"/>
              </inv:group>
            </inv:root>
            """u8);
        XmlXPathNode root = XmlXPathDocument.Create(doc).RootNode;

        // Multi-predicate filtering over atomic sequence (ApplyPredicates in-place pool).
        XdmSequence filtered = XmlXPath2Expression.Compile("(1 to 50)[. mod 2 eq 0][. gt 10][position() le 5]").Evaluate(root);
        Enumerable.Range(0, filtered.Count).Select(i => filtered[i].AsInteger()).ShouldBe(new long[] { 12, 14, 16, 18, 20 });

        // Fused descendant-child with multiple predicates across multiple source groups.
        XdmSequence lines = XmlXPath2Expression.Compile("//inv:group//inv:line[xs:integer(@amt) ge 15][position() le 2]/@id", s_ns).Evaluate(root);
        NUnit.Framework.Assert.That(Enumerable.Range(0, lines.Count).Select(i => lines[i].StringValue), Is.EqualTo(new[] { "2", "3", "5", "6" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // Nested predicates force simultaneous rental of multiple pooled lists.
        XdmSequence nested = XmlXPath2Expression.Compile("//inv:group[count(inv:line[xs:integer(@amt) gt 15][position() gt 1]) ge 1]/@id", s_ns).Evaluate(root);
        NUnit.Framework.Assert.That(Enumerable.Range(0, nested.Count).Select(i => nested[i].StringValue), Is.EqualTo(new[] { "g1" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // Reverse axes using pooled node lists.
        XmlXPath2Expression.Compile("//inv:line[@id='3']/ancestor::*[1]/@id", s_ns).EvaluateString(root).ShouldBe("g1");
        XmlXPath2Expression.Compile("//inv:line[@id='3']/preceding-sibling::*[1]/@id", s_ns).EvaluateString(root).ShouldBe("2");
        XmlXPath2Expression.Compile("//inv:line[@id='5']/preceding::inv:line[1]/@id", s_ns).EvaluateString(root).ShouldBe("4");

        // Pooled sequence, for, simple map, union/intersect/except.
        XmlXPath2Expression.Compile("count((//inv:line[@id='1'], //inv:line[@id='2']) | //inv:line)", s_ns).Evaluate(root)[0].AsInteger().ShouldBe(6L);
        XmlXPath2Expression.Compile("count(//inv:line[@amt='20'] intersect //inv:line[@id='2'])", s_ns).Evaluate(root)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("count(//inv:line except //inv:line[@id='2'])", s_ns).Evaluate(root)[0].AsInteger().ShouldBe(5L);
        Enumerable.Range(0, 3).Select(i =>
            XmlXPath2Expression.Compile("for $x in (1, 2, 3) return $x * 2").Evaluate(root)[i].AsInteger()).ShouldBe(new long[] { 2, 4, 6 });
        Enumerable.Range(0, 3).Select(i =>
            XmlXPath2Expression.Compile("(1, 2, 3) ! (. * 10)").Evaluate(root)[i].AsInteger()).ShouldBe(new long[] { 10, 20, 30 });
    }

    [Test]
    public void Pooled_scratch_lists_recover_cleanly_after_evaluation_exception()
    {
        using XmlDocument doc = XmlDocument.Parse("<r><a>1</a><a>2</a><a>3</a></r>"u8);
        XmlXPathNode root = XmlXPathDocument.Create(doc).RootNode;
        var tight = new XmlXPath2Context { Options = new XmlXPath2Options { MaxEvaluationSteps = 4 } };

        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            XmlXPath2Expression.Compile("(1 to 100)[. mod 2 eq 0][. gt 10]").Evaluate(root, tight));

        // Subsequent evaluation reuses the thread-static state and pooled lists cleanly.
        Enumerable.Range(0, 2).Select(i =>
            XmlXPath2Expression.Compile("(1 to 14)[. mod 2 eq 0][. gt 10]").Evaluate(root)[i].AsInteger()).ShouldBe(new long[] { 12, 14 });
    }

    [Test]
    public void Parser_overflows_stack_token_buffer_above_128_tokens_and_returns_pooled_array_on_error()
    {
        // sum((1, 2, ..., 80)) => 164 tokens (> 128 stackalloc buffer) with shallow AST depth.
        string expr = $"sum(({string.Join(", ", Enumerable.Range(1, 80))}))";
        using XmlDocument doc = XmlDocument.Parse("<r/>"u8);
        XmlXPathNode root = XmlXPathDocument.Create(doc).RootNode;
        XmlXPath2Expression.Compile(expr).Evaluate(root)[0].AsInteger().ShouldBe(3240L);

        // Error during parsing after token growth (> 128 tokens) still disposes pooled array cleanly.
        string badParse = $"sum(({string.Join(", ", Enumerable.Range(1, 80))}, ))";
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(badParse));

        // Error during lexing after token growth (> 128 tokens) still disposes pooled array cleanly.
        string badLex = $"sum(({string.Join(", ", Enumerable.Range(1, 80))}, #))";
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile(badLex));

        // Confirm valid long expression still evaluates identically after error paths.
        XmlXPath2Expression.Compile(expr).Evaluate(root)[0].AsInteger().ShouldBe(3240L);
    }
}
