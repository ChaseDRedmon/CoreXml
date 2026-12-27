using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath2.Tests;

public sealed class XdmAndFunctionsTests
{
    [Test]
    public void ExactDecimalMath_AndRoundHalfToEven_AvoidsFloatDrift()
    {
        using XmlDocument doc = XmlDocument.Parse("<inv><l>0.1</l><l>0.2</l><l>1.005</l></inv>");
        XmlXPath2Expression.Compile("xs:decimal('0.1') + xs:decimal('0.2')").EvaluateDecimal(doc).ShouldBe(0.3m);
        XmlXPath2Expression.Compile("xs:decimal('0.1') + xs:decimal('0.2') eq xs:decimal('0.3')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("sum((/inv/l[1], /inv/l[2])/xs:decimal(.))").EvaluateDecimal(doc).ShouldBe(0.3m);
        XmlXPath2Expression.Compile("5 div 2").EvaluateDecimal(doc).ShouldBe(2.5m);
        XmlXPath2Expression.Compile("5 idiv 2").Evaluate(doc)[0].AsInteger().ShouldBe(2L);
        XmlXPath2Expression.Compile("5 mod 2").Evaluate(doc)[0].AsInteger().ShouldBe(1L);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('2.5'))").EvaluateDecimal(doc).ShouldBe(2m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('3.5'))").EvaluateDecimal(doc).ShouldBe(4m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1.235'), 2)").EvaluateDecimal(doc).ShouldBe(1.24m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1.245'), 2)").EvaluateDecimal(doc).ShouldBe(1.24m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1250'), -2)").EvaluateDecimal(doc).ShouldBe(1200m);
        XmlXPath2Expression.Compile("round-half-to-even(xs:decimal('1050'), -2)").EvaluateDecimal(doc).ShouldBe(1000m);
        XmlXPath2Expression.Compile("avg((xs:decimal('0.1'), xs:decimal('0.2'), xs:decimal('1.005')))").EvaluateDecimal(doc).ShouldBe(0.435m);
        XmlXPath2Expression.Compile("min((xs:decimal('0.2'), xs:decimal('0.1'), xs:decimal('1.0')))").EvaluateDecimal(doc).ShouldBe(0.1m);
        XmlXPath2Expression.Compile("max((xs:decimal('0.2'), xs:decimal('0.1'), xs:decimal('1.0')))").EvaluateDecimal(doc).ShouldBe(1.0m);
        XmlXPath2Expression.Compile("round(xs:decimal('2.5'))").EvaluateDecimal(doc).ShouldBe(3m);
        XmlXPath2Expression.Compile("round(xs:decimal('-2.5'))").EvaluateDecimal(doc).ShouldBe(-2m);
        XmlXPath2Expression.Compile("abs(xs:decimal('-3.5'))").EvaluateDecimal(doc).ShouldBe(3.5m);
        XmlXPath2Expression.Compile("ceiling(xs:decimal('2.1'))").EvaluateDecimal(doc).ShouldBe(3m);
        XmlXPath2Expression.Compile("floor(xs:decimal('2.9'))").EvaluateDecimal(doc).ShouldBe(2m);
    }

    [Test]
    public void TemporalTypes_ParsingArithmeticAndTimezones()
    {
        var leapAdded = XdmDate.Parse("2024-01-31") + XdmDuration.Parse("P1M");
        leapAdded.ToString().ShouldBe("2024-02-29");
        (XdmDate.Parse("2023-01-31") + XdmDuration.Parse("P1M")).ToString().ShouldBe("2023-02-28");
        (XdmDate.Parse("2025-03-11") - XdmDate.Parse("2025-03-01")).ShouldBe(XdmDuration.FromSeconds(10 * 86400m));

        var dt1 = XdmDateTime.Parse("2025-05-01T12:00:00Z");
        var dt2 = XdmDateTime.Parse("2025-05-01T14:00:00+02:00");
        dt1.ValueEquals(dt2, TimeSpan.Zero).ShouldBeTrue();
        (dt1 - dt2).ShouldBe(XdmDuration.FromSeconds(0m));
        XdmDateTime.Parse("2025-05-01T24:00:00Z").ToString().ShouldBe("2025-05-02T00:00:00Z");

        var t = XdmTime.Parse("23:30:00") + XdmDuration.Parse("PT1H15M");
        t.ToString().ShouldBe("00:45:00");

        (XdmDuration.Parse("P1M") + XdmDuration.Parse("P2M")).ShouldBe(XdmDuration.Parse("P3M"));
        (XdmDuration.Parse("PT5M") * 3m).ShouldBe(XdmDuration.Parse("PT15M"));
        (XdmDuration.Parse("PT5M") * 2.0).ShouldBe(XdmDuration.Parse("PT10M"));

        using XmlDocument doc = XmlDocument.Parse("<r/>");
        XmlXPath2Expression.Compile("xs:date('2025-05-01') + xs:dayTimeDuration('P30D')").EvaluateString(doc).ShouldBe("2025-05-31");
        XmlXPath2Expression.Compile("year-from-date(xs:date('2025-05-01'))").EvaluateString(doc).ShouldBe("2025");
        XmlXPath2Expression.Compile("month-from-date(xs:date('2025-05-01'))").EvaluateString(doc).ShouldBe("5");
        XmlXPath2Expression.Compile("day-from-date(xs:date('2025-05-01'))").EvaluateString(doc).ShouldBe("1");
        XmlXPath2Expression.Compile("hours-from-dateTime(xs:dateTime('2025-05-01T14:35:12.5Z'))").EvaluateString(doc).ShouldBe("14");
        XmlXPath2Expression.Compile("minutes-from-dateTime(xs:dateTime('2025-05-01T14:35:12.5Z'))").EvaluateString(doc).ShouldBe("35");
        XmlXPath2Expression.Compile("seconds-from-dateTime(xs:dateTime('2025-05-01T14:35:12.5Z'))").EvaluateDecimal(doc).ShouldBe(12.5m);
        XmlXPath2Expression.Compile("timezone-from-dateTime(xs:dateTime('2025-05-01T14:35:12Z'))").EvaluateString(doc).ShouldBe("PT0S");
        XmlXPath2Expression.Compile("adjust-time-to-timezone(xs:time('08:00:00Z'), xs:dayTimeDuration('PT2H'))").EvaluateString(doc).ShouldBe("10:00:00+02:00");
        XmlXPath2Expression.Compile("adjust-dateTime-to-timezone(xs:dateTime('2025-05-01T08:00:00Z'), ())").EvaluateString(doc).ShouldBe("2025-05-01T08:00:00");
        XmlXPath2Expression.Compile("current-dateTime() eq current-dateTime()").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("exists(current-date()) and exists(current-time())").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("years-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger().ShouldBe(2L);
        XmlXPath2Expression.Compile("months-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger().ShouldBe(3L);
        XmlXPath2Expression.Compile("days-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger().ShouldBe(4L);
        XmlXPath2Expression.Compile("hours-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger().ShouldBe(5L);
        XmlXPath2Expression.Compile("minutes-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").Evaluate(doc)[0].AsInteger().ShouldBe(6L);
        XmlXPath2Expression.Compile("seconds-from-duration(xs:duration('P2Y3M4DT5H6M7.5S'))").EvaluateDecimal(doc).ShouldBe(7.5m);
    }

    [Test]
    public void Expressions_FlworQuantifiersSetOpsAndXPath3Subset()
    {
        using XmlDocument doc = XmlDocument.Parse("<root><n id='a'>1</n><n id='b'>2</n><n id='c'>3</n><m id='b'>2</m></root>");

        XmlXPath2Expression.Compile("string-join(for $i in 1 to 3 return string($i * 2), ' ')").EvaluateString(doc).ShouldBe("2 4 6");
        XmlXPath2Expression.Compile("let $a := 5, $b := $a * 2 return string($a + $b)").EvaluateString(doc).ShouldBe("15");
        XmlXPath2Expression.Compile("if (1 eq 1) then 'ok' else error()").EvaluateString(doc).ShouldBe("ok");
        XmlXPath2Expression.Compile("some $x in /root/n satisfies xs:integer($x) eq 2").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("every $x in /root/n satisfies xs:integer($x) > 1").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile("every $x in /root/n satisfies xs:integer($x) >= 1").EvaluateBoolean(doc).ShouldBeTrue();

        // union / intersect / except / is / << / >>
        XmlXPath2Expression.Compile("/root/n union /root/n").EvaluateNodes(doc).Count.ShouldBe(3);
        XmlXPath2Expression.Compile("(/root/n[1], /root/n[2]) intersect (/root/n[2], /root/n[3])").EvaluateNodes(doc).ShouldHaveSingleItem();
        XmlXPath2Expression.Compile("/root/n except /root/n[2]").EvaluateNodes(doc).Count.ShouldBe(2);
        XmlXPath2Expression.Compile("/root/n[1] is /root/n[1]").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("/root/n[1] << /root/n[3]").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("/root/n[3] >> /root/n[1]").EvaluateBoolean(doc).ShouldBeTrue();

        // XPath 3.1 simple map (!), string concat (||), arrow (=>), nested comments, escaped quotes
        XmlXPath2Expression.Compile("(: outer (: inner :) comment :) ('a', 'b', 'c') ! upper-case(.) => string-join('-')").EvaluateString(doc).ShouldBe("A-B-C");
        XmlXPath2Expression.Compile("'it''s ' || '\"quoted\"'").EvaluateString(doc).ShouldBe("it's \"quoted\"");

        // XPath 3.1 opt-out
        var no3 = new XmlXPath2Options { EnableXPath3Subset = false };
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("let $x := 1 return $x", options: no3));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("'a' || 'b'", options: no3));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("'a' => upper-case()", options: no3));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("/root/n ! string(.)", options: no3));
    }

    [Test]
    public void TypeChecks_InstanceOfCastAsCastableAsTreatAs_AndEQName()
    {
        var ns = new XmlNamespaceContext().AddNamespace("e", "urn:example:ns");
        using XmlDocument doc = XmlDocument.Parse("<e:root xmlns:e='urn:example:ns'><e:v>42</e:v><e:v>bad</e:v></e:root>");

        XmlXPath2Expression.Compile("42 instance of xs:integer").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("42 instance of xs:decimal").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("() instance of empty-sequence()").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("(1, 2, 3) instance of xs:integer+").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("/e:root instance of element(e:root)", ns).EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("/Q{urn:example:ns}root/Q{urn:example:ns}v[1]").EvaluateString(doc).ShouldBe("42");

        XmlXPath2Expression.Compile("'42' castable as xs:integer").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("'bad' castable as xs:integer").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile("() castable as xs:integer?").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("() castable as xs:integer").EvaluateBoolean(doc).ShouldBeFalse();
        XmlXPath2Expression.Compile("'42' cast as xs:integer").Evaluate(doc)[0].AsInteger().ShouldBe(42L);
        XmlXPath2Expression.Compile("(42 treat as xs:integer)").Evaluate(doc)[0].AsInteger().ShouldBe(42L);
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("('x' treat as xs:integer)").Evaluate(doc));
        XmlXPath2Expression.Compile("xs:token('  abc  ')").EvaluateString(doc).ShouldBe("abc");
        XmlXPath2Expression.Compile("xs:normalizedString(\"a\tb\")").EvaluateString(doc).ShouldBe("a b");
        XmlXPath2Expression.Compile("xs:NCName(' myName ')").EvaluateString(doc).ShouldBe("myName");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("xs:NCName('bad:name')").Evaluate(doc));
    }

    [Test]
    public void SequenceStringRegexAndNodeFunctions()
    {
        using XmlDocument doc = XmlDocument.Parse("<doc xml:lang='en-US' xml:base='https://example.org/dir/'><a id='x1'>one</a><a id='x2'>one</a><b xml:id='y1'>two</b></doc>");

        XmlXPath2Expression.Compile("empty(())").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("exists(/doc/a)").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("count(distinct-values(/doc/a))").Evaluate(doc)[0].AsInteger().ShouldBe(1);
        XmlXPath2Expression.Compile("deep-equal((1, 'a'), (1.0, 'a'))").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("string-join(index-of(('a', 'b', 'a'), 'a') ! string(.), ' ')").EvaluateString(doc).ShouldBe("1 3");
        XmlXPath2Expression.Compile("string-join(insert-before(('a', 'b'), 2, 'x'), ' ')").EvaluateString(doc).ShouldBe("a x b");
        XmlXPath2Expression.Compile("string-join(remove(('a', 'b', 'c'), 2), ' ')").EvaluateString(doc).ShouldBe("a c");
        XmlXPath2Expression.Compile("string-join(reverse(('a', 'b', 'c')), ' ')").EvaluateString(doc).ShouldBe("c b a");
        XmlXPath2Expression.Compile("string-join(subsequence(('a', 'b', 'c', 'd'), 2, 2), ' ')").EvaluateString(doc).ShouldBe("b c");
        XmlXPath2Expression.Compile("exactly-one(zero-or-one(one-or-more('a')))").EvaluateString(doc).ShouldBe("a");
        XmlXPath2Expression.Compile("unordered('b')").EvaluateString(doc).ShouldBe("b");

        XmlXPath2Expression.Compile("upper-case('hello')").EvaluateString(doc).ShouldBe("HELLO");
        XmlXPath2Expression.Compile("lower-case('WORLD')").EvaluateString(doc).ShouldBe("world");
        XmlXPath2Expression.Compile("translate('abc', 'b', '-')").EvaluateString(doc).ShouldBe("a-c");
        XmlXPath2Expression.Compile("contains('abcdef', 'cd') and starts-with('abcdef', 'ab') and ends-with('abcdef', 'ef')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("substring-before('ab:cd', ':')").EvaluateString(doc).ShouldBe("ab");
        XmlXPath2Expression.Compile("substring-after('ab:cd', ':')").EvaluateString(doc).ShouldBe("cd");
        XmlXPath2Expression.Compile("compare('a', 'b')").Evaluate(doc)[0].AsInteger().ShouldBe(-1L);
        XmlXPath2Expression.Compile("codepoints-to-string((65, 66))").EvaluateString(doc).ShouldBe("AB");
        XmlXPath2Expression.Compile("string-join(string-to-codepoints('AB') ! string(.), ' ')").EvaluateString(doc).ShouldBe("65 66");
        XmlXPath2Expression.Compile("encode-for-uri('a b/c')").EvaluateString(doc).ShouldBe("a%20b%2Fc");
        XmlXPath2Expression.Compile("normalize-unicode('\u00E9', 'NFD')").EvaluateString(doc).ShouldBe("e\u0301");
        XmlXPath2Expression.Compile("substring('abcd', 2, 2)").EvaluateString(doc).ShouldBe("bc");
        XmlXPath2Expression.Compile("string-length(codepoints-to-string((128512, 65)))").Evaluate(doc)[0].AsInteger().ShouldBe(2L);

        // NonBacktracking regex
        XmlXPath2Expression.Compile("matches('DE123456789', '^DE[0-9]{9}$')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("matches('abc', 'ABC', 'i')").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("replace('123-45', '[0-9]+', '[$0]')").EvaluateString(doc).ShouldBe("[123]-[45]");
        XmlXPath2Expression.Compile("string-join(tokenize('a, b;  c', '[,;]\\s+'), '|')").EvaluateString(doc).ShouldBe("a|b|c");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("replace('abc', 'x*', 'y')").Evaluate(doc));
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPath2Expression.Compile("tokenize('abc', '')").Evaluate(doc));

        // Node/QName/lang/id/base-uri
        XmlXPath2Expression.Compile("id('y1')").EvaluateString(doc).ShouldBe("two");
        XmlXPath2Expression.Compile("lang('en', /doc/a[1])").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("base-uri(/doc/a[1])").EvaluateString(doc).ShouldBe("https://example.org/dir/");
        XmlXPath2Expression.Compile("local-name-from-QName(node-name(/doc/a[1]))").EvaluateString(doc).ShouldBe("a");
        XmlXPath2Expression.Compile("prefix-from-QName(QName('urn:p', 'p:x'))").EvaluateString(doc).ShouldBe("p");
        XmlXPath2Expression.Compile("namespace-uri-from-QName(QName('urn:p', 'p:x'))").EvaluateString(doc).ShouldBe("urn:p");
        XmlXPath2Expression.Compile("namespace-uri-for-prefix('xml', /doc) eq 'http://www.w3.org/XML/1998/namespace'").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("exists(in-scope-prefixes(/doc))").EvaluateBoolean(doc).ShouldBeTrue();
        XmlXPath2Expression.Compile("local-name-from-QName(resolve-QName('x', /doc))").EvaluateString(doc).ShouldBe("x");
        XmlXPath2Expression.Compile("data(/doc/a[1])").EvaluateString(doc).ShouldBe("one");
        XmlXPath2Expression.Compile("name(root(/doc/a[1])/*)").EvaluateString(doc).ShouldBe("doc");

        // Reverse axis proximity positions
        XmlXPath2Expression.Compile("/doc/b/preceding-sibling::*[1]/@id").EvaluateString(doc).ShouldBe("x2");
        XmlXPath2Expression.Compile("/doc/b/preceding-sibling::*[2]/@id").EvaluateString(doc).ShouldBe("x1");

        // '//child[1]' matches first child of each parent vs '(//child)[1]' matching first in document order
        using XmlDocument nested = XmlDocument.Parse("<r><g><i id='1'/><i id='2'/></g><g><i id='3'/><i id='4'/></g></r>");
        XmlXPath2Expression.Compile("string-join(//i[1]/@id, ' ')").EvaluateString(nested).ShouldBe("1 3");
        XmlXPath2Expression.Compile("(//i)[1]/@id").EvaluateString(nested).ShouldBe("1");
    }

    [Test]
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

        doc.EvaluateXPath2("doc-available('urn:codes')", ns, ctx).EffectiveBooleanValue().ShouldBeTrue();
        doc.EvaluateXPath2("doc-available('urn:missing')", ns, ctx).EffectiveBooleanValue().ShouldBeFalse();
        doc.EvaluateXPath2("/inv/curr = doc('urn:codes')/codes/c", ns, ctx).EffectiveBooleanValue().ShouldBeTrue();
        doc.EvaluateXPath2("/inv/curr = document('urn:codes')/codes/c", ns, ctx).EffectiveBooleanValue().ShouldBeTrue();
        XmlXPath2Expression.Compile("fnx:double-it(xs:decimal(/inv/net) * $tax)", ns).EvaluateDecimal(doc, ctx).ShouldBe(38m);
        doc.SelectSingleNodeXPath2("/inv/curr", ns, ctx)!.Value.StringValue.ShouldBe("EUR");
        doc.SelectNodesXPath2("/inv/net", ns, ctx).ShouldHaveSingleItem();
    }
}
