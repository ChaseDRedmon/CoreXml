using System.Text.Xml.Dom;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;
using Xunit;

namespace SystemTextXml.XPath2.Tests;

public sealed class XdmAndFunctionsTests
{
    [Fact]
    public void ExactDecimalMath_AndRoundHalfToEven_AvoidsFloatDrift()
    {
        using XmlDocument doc = XmlDocument.Parse("<inv><l>0.1</l><l>0.2</l><l>1.005</l></inv>");
        Assert.Equal(0.3m, XmlXPath2Expression.Compile("xs:decimal('0.1') + xs:decimal('0.2')").EvaluateDecimal(doc));
        Assert.True(XmlXPath2Expression.Compile("xs:decimal('0.1') + xs:decimal('0.2') eq xs:decimal('0.3')").EvaluateBoolean(doc));
        Assert.Equal(0.3m, XmlXPath2Expression.Compile("sum((/inv/l[1], /inv/l[2])/xs:decimal(.))").EvaluateDecimal(doc));
        Assert.Equal(2.5m, XmlXPath2Expression.Compile("5 div 2").EvaluateDecimal(doc));
        Assert.Equal(2L, XmlXPath2Expression.Compile("5 idiv 2").Evaluate(doc)[0].AsInteger());
        Assert.Equal(1L, XmlXPath2Expression.Compile("5 mod 2").Evaluate(doc)[0].AsInteger());
        Assert.Equal(2m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('2.5'))").EvaluateDecimal(doc));
        Assert.Equal(4m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('3.5'))").EvaluateDecimal(doc));
        Assert.Equal(1.24m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1.235'), 2)").EvaluateDecimal(doc));
        Assert.Equal(1.24m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1.245'), 2)").EvaluateDecimal(doc));
        Assert.Equal(1200m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1250'), -2)").EvaluateDecimal(doc));
        Assert.Equal(1000m, XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1050'), -2)").EvaluateDecimal(doc));
        Assert.Equal(0.435m, XmlXPath2Expression.Compile("avg((xs:decimal('0.1'), xs:decimal('0.2'), xs:decimal('1.005')))").EvaluateDecimal(doc));
        Assert.Equal(0.1m, XmlXPath2Expression.Compile("min((xs:decimal('0.2'), xs:decimal('0.1'), xs:decimal('1.0')))").EvaluateDecimal(doc));
        Assert.Equal(1.0m, XmlXPath2Expression.Compile("max((xs:decimal('0.2'), xs:decimal('0.1'), xs:decimal('1.0')))").EvaluateDecimal(doc));
        Assert.Equal(3m, XmlXPath2Expression.Compile("round(xs:decimal('2.5'))").EvaluateDecimal(doc));
        Assert.Equal(-2m, XmlXPath2Expression.Compile("round(xs:decimal('-2.5'))").EvaluateDecimal(doc));
        Assert.Equal(3.5m, XmlXPath2Expression.Compile("abs(xs:decimal('-3.5'))").EvaluateDecimal(doc));
        Assert.Equal(3m, XmlXPath2Expression.Compile("ceiling(xs:decimal('2.1'))").EvaluateDecimal(doc));
        Assert.Equal(2m, XmlXPath2Expression.Compile("floor(xs:decimal('2.9'))").EvaluateDecimal(doc));
    }

    [Fact]
    public void TemporalTypes_ParsingArithmeticAndTimezones()
    {
        var leapAdded = XdmDate.Parse("2024-01-31") + XdmDuration.Parse("P1M");
        Assert.Equal("2024-02-29", leapAdded.ToString());
        Assert.Equal("2023-02-28", (XdmDate.Parse("2023-01-31") + XdmDuration.Parse("P1M")).ToString());
        Assert.Equal(XdmDuration.FromSeconds(10 * 86400m), XdmDate.Parse("2025-03-11") - XdmDate.Parse("2025-03-01"));

        var dt1 = XdmDateTime.Parse("2025-05-01T12:00:00Z");
        var dt2 = XdmDateTime.Parse("2025-05-01T14:00:00+02:00");
        Assert.True(dt1.ValueEquals(dt2, TimeSpan.Zero));
        Assert.Equal(XdmDuration.FromSeconds(0m), dt1 - dt2);
        Assert.Equal("2025-05-02T00:00:00Z", XdmDateTime.Parse("2025-05-01T24:00:00Z").ToString());

        var t = XdmTime.Parse("23:30:00") + XdmDuration.Parse("PT1H15M");
        Assert.Equal("00:45:00", t.ToString());

        Assert.Equal(XdmDuration.Parse("P3M"), XdmDuration.Parse("P1M") + XdmDuration.Parse("P2M"));
        Assert.Equal(XdmDuration.Parse("PT15M"), XdmDuration.Parse("PT5M") * 3m);
        Assert.Equal(XdmDuration.Parse("PT10M"), XdmDuration.Parse("PT5M") * 2.0);

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        Assert.Equal("2025-05-31", XmlXPath2Expression.Compile("xs:date('2025-05-01') + xs:dayTimeDuration('P30D')").EvaluateString(doc));
        Assert.Equal("2025", XmlXPath2Expression.Compile("year-from-date(xs:date('2025-05-01'))").EvaluateString(doc));
        Assert.Equal("5", XmlXPath2Expression.Compile("month-from-date(xs:date('2025-05-01'))").EvaluateString(doc));
        Assert.Equal("1", XmlXPath2Expression.Compile("day-from-date(xs:date('2025-05-01'))").EvaluateString(doc));
        Assert.Equal("14", XmlXPath2Expression.Compile("hours-from-dateTime(xs:dateTime('2025-05-01T14:35:12.5Z'))").EvaluateString(doc));
        Assert.Equal("35", XmlXPath2Expression.Compile("minutes-from-dateTime(xs:dateTime('2025-05-01T14:35:12.5Z'))").EvaluateString(doc));
        Assert.Equal(12.5m, XmlXPath2Expression.Compile("seconds-from-dateTime(xs:dateTime('2025-05-01T14:35:12.5Z'))").EvaluateDecimal(doc));
        Assert.Equal("PT0S", XmlXPath2Expression.Compile("timezone-from-dateTime(xs:dateTime('2025-05-01T14:35:12Z'))").EvaluateString(doc));
        Assert.Equal("10:00:00+02:00", XmlXPath2Expression.Compile("adjust-time-to-timezone(xs:time('08:00:00Z'), xs:dayTimeDuration('PT2H'))").EvaluateString(doc));
        Assert.Equal("2025-05-01T08:00:00", XmlXPath2Expression.Compile("adjust-dateTime-to-timezone(xs:dateTime('2025-05-01T08:00:00Z'), ())").EvaluateString(doc));
        Assert.True(XmlXPath2Expression.Compile("current-dateTime() eq current-dateTime()").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("exists(current-date()) and exists(current-time())").EvaluateBoolean(doc));
        Assert.Equal(2L, XmlXPath2Expression.Compile("years-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(3L, XmlXPath2Expression.Compile("months-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(4L, XmlXPath2Expression.Compile("days-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(5L, XmlXPath2Expression.Compile("hours-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(6L, XmlXPath2Expression.Compile("minutes-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger());
        Assert.Equal(7.5m, XmlXPath2Expression.Compile("seconds-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").EvaluateDecimal(doc));
    }

    [Fact]
    public void Expressions_FlworQuantifiersSetOpsAndXPath3Subset()
    {
        using XmlDocument doc = XmlDocument.Parse("<root><n id='a'>1</n><n id='b'>2</n><n id='c'>3</n><m id='b'>2</m></root>");

        Assert.Equal("2 4 6", XmlXPath2Expression.Compile("string-join(for $i in 1 to 3 return string($i * 2), ' ')").EvaluateString(doc));
        Assert.Equal("15", XmlXPath2Expression.Compile("let $a := 5, $b := $a * 2 return string($a + $b)").EvaluateString(doc));
        Assert.Equal("ok", XmlXPath2Expression.Compile("if (1 eq 1) then 'ok' else error()").EvaluateString(doc));
        Assert.True(XmlXPath2Expression.Compile("some $x in /root/n satisfies xs:integer($x) eq 2").EvaluateBoolean(doc));
        Assert.False(XmlXPath2Expression.Compile("every $x in /root/n satisfies xs:integer($x) > 1").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("every $x in /root/n satisfies xs:integer($x) >= 1").EvaluateBoolean(doc));

        // union / intersect / except / is / << / >>
        Assert.Equal(3, XmlXPath2Expression.Compile("/root/n union /root/n").EvaluateNodes(doc).Count);
        Assert.Single(XmlXPath2Expression.Compile("(/root/n[1], /root/n[2]) intersect (/root/n[2], /root/n[3])").EvaluateNodes(doc));
        Assert.Equal(2, XmlXPath2Expression.Compile("/root/n except /root/n[2]").EvaluateNodes(doc).Count);
        Assert.True(XmlXPath2Expression.Compile("/root/n[1] is /root/n[1]").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("/root/n[1] << /root/n[3]").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("/root/n[3] >> /root/n[1]").EvaluateBoolean(doc));

        // XPath 3.1 simple map (!), string concat (||), arrow (=>), nested comments, escaped quotes
        Assert.Equal("A-B-C", XmlXPath2Expression.Compile("(: outer (: inner :) comment :) ('a', 'b', 'c') ! upper-case(.) => string-join('-')").EvaluateString(doc));
        Assert.Equal("it's \"quoted\"", XmlXPath2Expression.Compile("'it''s ' || '\"quoted\"'").EvaluateString(doc));

        // XPath 3.1 opt-out
        var no3 = new XmlXPath2Options { EnableXPath3Subset = false };
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("let $x := 1 return $x", options: no3));
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("'a' || 'b'", options: no3));
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("'a' => upper-case()", options: no3));
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("/root/n ! string(.)", options: no3));
    }

    [Fact]
    public void TypeChecks_InstanceOfCastAsCastableAsTreatAs_AndEQName()
    {
        var ns = new XmlNamespaceContext().AddNamespace("e", "urn:example:ns");
        using XmlDocument doc = XmlDocument.Parse("<e:root xmlns:e='urn:example:ns'><e:v>42</e:v><e:v>bad</e:v></e:root>");

        Assert.True(XmlXPath2Expression.Compile("42 instance of xs:integer").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("42 instance of xs:decimal").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("() instance of empty-sequence()").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("(1, 2, 3) instance of xs:integer+").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("/e:root instance of element(e:root)", ns).EvaluateBoolean(doc));
        Assert.Equal("42", XmlXPath2Expression.Compile("/Q{urn:example:ns}root/Q{urn:example:ns}v[1]").EvaluateString(doc));

        Assert.True(XmlXPath2Expression.Compile("'42' castable as xs:integer").EvaluateBoolean(doc));
        Assert.False(XmlXPath2Expression.Compile("'bad' castable as xs:integer").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("() castable as xs:integer?").EvaluateBoolean(doc));
        Assert.False(XmlXPath2Expression.Compile("() castable as xs:integer").EvaluateBoolean(doc));
        Assert.Equal(42L, XmlXPath2Expression.Compile("'42' cast as xs:integer").Evaluate(doc)[0].AsInteger());
        Assert.Equal(42L, XmlXPath2Expression.Compile("(42 treat as xs:integer)").Evaluate(doc)[0].AsInteger());
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("('x' treat as xs:integer)").Evaluate(doc));
        Assert.Equal("abc", XmlXPath2Expression.Compile("xs:token('  abc  ')").EvaluateString(doc));
        Assert.Equal("a b", XmlXPath2Expression.Compile("xs:normalizedString(\"a\tb\")").EvaluateString(doc));
        Assert.Equal("myName", XmlXPath2Expression.Compile("xs:NCName(' myName ')").EvaluateString(doc));
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("xs:NCName('bad:name')").Evaluate(doc));
    }

    [Fact]
    public void SequenceStringRegexAndNodeFunctions()
    {
        using XmlDocument doc = XmlDocument.Parse("<doc xml:lang='en-US' xml:base='https://example.org/dir/'><a id='x1'>one</a><a id='x2'>one</a><b xml:id='y1'>two</b></doc>");

        Assert.True(XmlXPath2Expression.Compile("empty(())").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("exists(/doc/a)").EvaluateBoolean(doc));
        Assert.Equal(1, XmlXPath2Expression.Compile("count(distinct-values(/doc/a))").Evaluate(doc)[0].AsInteger());
        Assert.True(XmlXPath2Expression.Compile("deep-equal((1, 'a'), (1.0, 'a'))").EvaluateBoolean(doc));
        Assert.Equal("1 3", XmlXPath2Expression.Compile("string-join(index-of(('a', 'b', 'a'), 'a') ! string(.), ' ')").EvaluateString(doc));
        Assert.Equal("a x b", XmlXPath2Expression.Compile("string-join(insert-before(('a', 'b'), 2, 'x'), ' ')").EvaluateString(doc));
        Assert.Equal("a c", XmlXPath2Expression.Compile("string-join(remove(('a', 'b', 'c'), 2), ' ')").EvaluateString(doc));
        Assert.Equal("c b a", XmlXPath2Expression.Compile("string-join(reverse(('a', 'b', 'c')), ' ')").EvaluateString(doc));
        Assert.Equal("b c", XmlXPath2Expression.Compile("string-join(subsequence(('a', 'b', 'c', 'd'), 2, 2), ' ')").EvaluateString(doc));
        Assert.Equal("a", XmlXPath2Expression.Compile("exactly-one(zero-or-one(one-or-more('a')))").EvaluateString(doc));
        Assert.Equal("b", XmlXPath2Expression.Compile("unordered('b')").EvaluateString(doc));

        Assert.Equal("HELLO", XmlXPath2Expression.Compile("upper-case('hello')").EvaluateString(doc));
        Assert.Equal("world", XmlXPath2Expression.Compile("lower-case('WORLD')").EvaluateString(doc));
        Assert.Equal("a-c", XmlXPath2Expression.Compile("translate('abc', 'b', '-')").EvaluateString(doc));
        Assert.True(XmlXPath2Expression.Compile("contains('abcdef', 'cd') and starts-with('abcdef', 'ab') and ends-with('abcdef', 'ef')").EvaluateBoolean(doc));
        Assert.Equal("ab", XmlXPath2Expression.Compile("substring-before('ab:cd', ':')").EvaluateString(doc));
        Assert.Equal("cd", XmlXPath2Expression.Compile("substring-after('ab:cd', ':')").EvaluateString(doc));
        Assert.Equal(-1L, XmlXPath2Expression.Compile("compare('a', 'b')").Evaluate(doc)[0].AsInteger());
        Assert.Equal("AB", XmlXPath2Expression.Compile("codepoints-to-string((65, 66))").EvaluateString(doc));
        Assert.Equal("65 66", XmlXPath2Expression.Compile("string-join(string-to-codepoints('AB') ! string(.), ' ')").EvaluateString(doc));
        Assert.Equal("a%20b%2Fc", XmlXPath2Expression.Compile("encode-for-uri('a b/c')").EvaluateString(doc));
        Assert.Equal("e\u0301", XmlXPath2Expression.Compile("normalize-unicode('\u00E9', 'NFD')").EvaluateString(doc));
        Assert.Equal("bc", XmlXPath2Expression.Compile("substring('abcd', 2, 2)").EvaluateString(doc));
        Assert.Equal(2L, XmlXPath2Expression.Compile("string-length(codepoints-to-string((128512, 65)))").Evaluate(doc)[0].AsInteger());

        // NonBacktracking regex
        Assert.True(XmlXPath2Expression.Compile("matches('DE123456789', '^DE[0-9]{9}$')").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("matches('abc', 'ABC', 'i')").EvaluateBoolean(doc));
        Assert.Equal("[123]-[45]", XmlXPath2Expression.Compile("replace('123-45', '[0-9]+', '[$0]')").EvaluateString(doc));
        Assert.Equal("a|b|c", XmlXPath2Expression.Compile("string-join(tokenize('a, b;  c', '[,;]\\s+'), '|')").EvaluateString(doc));
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("replace('abc', 'x*', 'y')").Evaluate(doc));
        Assert.Throws<XmlXPathException>(() => XmlXPath2Expression.Compile("tokenize('abc', '')").Evaluate(doc));

        // Node/QName/lang/id/base-uri
        Assert.Equal("two", XmlXPath2Expression.Compile("id('y1')").EvaluateString(doc));
        Assert.True(XmlXPath2Expression.Compile("lang('en', /doc/a[1])").EvaluateBoolean(doc));
        Assert.Equal("https://example.org/dir/", XmlXPath2Expression.Compile("base-uri(/doc/a[1])").EvaluateString(doc));
        Assert.Equal("a", XmlXPath2Expression.Compile("local-name-from-QName(node-name(/doc/a[1]))").EvaluateString(doc));
        Assert.Equal("p", XmlXPath2Expression.Compile("prefix-from-QName(QName('urn:p', 'p:x'))").EvaluateString(doc));
        Assert.Equal("urn:p", XmlXPath2Expression.Compile("namespace-uri-from-QName(QName('urn:p', 'p:x'))").EvaluateString(doc));
        Assert.True(XmlXPath2Expression.Compile("namespace-uri-for-prefix('xml', /doc) eq 'http://www.w3.org/XML/1998/namespace'").EvaluateBoolean(doc));
        Assert.True(XmlXPath2Expression.Compile("exists(in-scope-prefixes(/doc))").EvaluateBoolean(doc));
        Assert.Equal("x", XmlXPath2Expression.Compile("local-name-from-QName(resolve-QName('x', /doc))").EvaluateString(doc));
        Assert.Equal("one", XmlXPath2Expression.Compile("data(/doc/a[1])").EvaluateString(doc));
        Assert.Equal("doc", XmlXPath2Expression.Compile("name(root(/doc/a[1])/*)").EvaluateString(doc));

        // Reverse axis proximity positions
        Assert.Equal("x2", XmlXPath2Expression.Compile("/doc/b/preceding-sibling::*[1]/@id").EvaluateString(doc));
        Assert.Equal("x1", XmlXPath2Expression.Compile("/doc/b/preceding-sibling::*[2]/@id").EvaluateString(doc));

        // '//child[1]' matches first child of each parent vs '(//child)[1]' matching first in document order
        using XmlDocument nested = XmlDocument.Parse("<r><g><i id='1'/><i id='2'/></g><g><i id='3'/><i id='4'/></g></r>");
        Assert.Equal("1 3", XmlXPath2Expression.Compile("string-join(//i[1]/@id, ' ')").EvaluateString(nested));
        Assert.Equal("1", XmlXPath2Expression.Compile("(//i)[1]/@id").EvaluateString(nested));
    }

    [Fact]
    public void CustomResolvers_AndDocumentExtensions_Work()
    {
        var docResolver = new DictionaryXmlXPath2DocumentResolver()
            .Add("urn:codes", "<codes><c>EUR</c><c>USD</c></codes>");

        var ctx = new XmlXPath2Context
        {
            DocumentResolver = docResolver,
        }
        .SetVariable("tax", XdmSequence.Singleton(XdmItem.FromDecimal(0.19m)))
        .SetFunction("double-it", static (args, _) => XdmSequence.Singleton(XdmItem.FromDecimal(args[0][0].AsDecimal() * 2m)), "urn:custom");

        var ns = new XmlNamespaceContext().AddNamespace("fnx", "urn:custom");
        using XmlDocument doc = XmlDocument.Parse("<inv><curr>EUR</curr><net>100</net></inv>");

        Assert.True(doc.EvaluateXPath2("doc-available('urn:codes')", ns, ctx).EffectiveBooleanValue());
        Assert.False(doc.EvaluateXPath2("doc-available('urn:missing')", ns, ctx).EffectiveBooleanValue());
        Assert.True(doc.EvaluateXPath2("/inv/curr = doc('urn:codes')/codes/c", ns, ctx).EffectiveBooleanValue());
        Assert.True(doc.EvaluateXPath2("/inv/curr = document('urn:codes')/codes/c", ns, ctx).EffectiveBooleanValue());
        Assert.Equal(38m, XmlXPath2Expression.Compile("fnx:double-it(xs:decimal(/inv/net) * $tax)", ns).EvaluateDecimal(doc, ctx));
        Assert.Equal("EUR", doc.SelectSingleNodeXPath2("/inv/curr", ns, ctx)!.Value.StringValue);
        Assert.Single(doc.SelectNodesXPath2("/inv/net", ns, ctx));
    }
}
