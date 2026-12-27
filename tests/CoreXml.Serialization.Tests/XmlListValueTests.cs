using System.Collections;
using CoreXml;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlListValueTests
{
    private static readonly char[] Separators = [' ', '\t', '\r', '\n'];
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(63)]
    [TestCase(257)]
    [TestCase(4097)]
    public void ListSeparatorsAreOnlyXmlWhitespace(int width)
    {
        string gap = new string(' ', width) + "\r\t\n";
        string input = gap + "first\u00A0second" + gap + "a\u0085b\u2028c" + gap + "last" + gap;
        var expected = input.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var strings = ReaderContentConversion.ChangeType(input, typeof(string[,])).ShouldBeOfType<string[]>();
        NUnit.Framework.Assert.That(strings, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var objects = ReaderContentConversion.ChangeType(input, typeof(object[])).ShouldBeOfType<object[]>();
        NUnit.Framework.Assert.That(objects.Cast<string>(), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        objects[0] = 42;
        foreach (Type type in new[] { typeof(IEnumerable), typeof(IList), typeof(ICollection) })
        {
            var list = ReaderContentConversion.ChangeType(input, type).ShouldBeOfType<List<string>>();
            NUnit.Framework.Assert.That(list, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        ReaderContentConversion.ChangeType(gap, typeof(int[])).ShouldBeOfType<int[]>().ShouldBeEmpty();
        ReaderContentConversion.ChangeType(gap, typeof(object[])).ShouldNotBeSameAs(ReaderContentConversion.ChangeType(gap, typeof(object[])));
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(129)]
    [TestCase(4097)]
    public void StringArraysKeepExactTokensAndIndependentStorage(int count)
    {
        string[] words = ["abc", "李", "\u0085\u00a0\u2028", "x😀"];
        string input = string.Join(" ", Enumerable.Range(0, count).Select(i => words[i % words.Length]));
        Check(input);
        Check(" " + input);
        Check(input + " ");
        Check("\t" + input + "\r\n");
        Check(input + "  last");
        Check(input + "\rnext");
        Check(input + "\nnext");
        Check(input + "\tnext");
        Check(input + " \t last");

        static void Check(string lexical)
        {
            var expected = lexical.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            var first = ReaderContentConversion.ChangeType(lexical, typeof(string[])).ShouldBeOfType<string[]>();
            var second = ReaderContentConversion.ChangeType(lexical, typeof(string[,])).ShouldBeOfType<string[]>();
            NUnit.Framework.Assert.That(first, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(second, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            second.ShouldNotBeSameAs(first);
            if (expected.Length == 1 && expected[0].Length == lexical.Length)
                first[0].ShouldBeSameAs(lexical);
        }
    }
    [TestCase(typeof(byte[,]),"+0 255 1")]
    [TestCase(typeof(short[]),"-32768 32767")]
    [TestCase(typeof(ushort[]),"65535 +0")]
    [TestCase(typeof(int[]),"-2147483648 +2147483647")]
    [TestCase(typeof(uint[]),"+0 4294967295")]
    [TestCase(typeof(long[]),"-9223372036854775808 9223372036854775807")]
    [TestCase(typeof(ulong[]),"+0 42.9 18446744073709551615")]
    [TestCase(typeof(float[]),"-0 INF -INF NaN 1.25E2")]
    [TestCase(typeof(double[]),"-0 INF -INF NaN -1.25E-2")]
    [TestCase(typeof(decimal[]),"+1.500 0.0 -2.0000")]
    [TestCase(typeof(bool[]),"true 1 false 0")]
    public void NumericTokensKeepTheReaderLexicalContract(Type type, string text)
    {
        Type item = type.GetElementType()!;
        string[] tokens = text.Split(' ');
        string input = string.Join("\r\n\t" + new string(' ', 512), tokens);
        var values = ReaderContentConversion.ChangeType(input, type).ShouldBeAssignableTo<Array>()!;
        values.Rank.ShouldBe(1);
        values.Length.ShouldBe(tokens.Length);
        for (int i = 0; i < tokens.Length; i++)
        {
            object expected = ReaderContentConversion.ChangeType(tokens[i], item);
            object actual = values.GetValue(i)!;
            actual.ShouldBe(expected);
            if (expected is float f) BitConverter.SingleToInt32Bits((float)actual).ShouldBe(BitConverter.SingleToInt32Bits(f));
            if (expected is double d) BitConverter.DoubleToInt64Bits((double)actual).ShouldBe(BitConverter.DoubleToInt64Bits(d));
            if (expected is decimal number) decimal.GetBits((decimal)actual).ShouldBe(decimal.GetBits(number));
        }
    }
    [TestCase(typeof(short[]),"32768")]
    [TestCase(typeof(sbyte[]),"-129")]
    [TestCase(typeof(ushort[]),"-1")]
    [TestCase(typeof(uint[]),"4294967296")]
    [TestCase(typeof(ulong[]),"-0.9")]
    [TestCase(typeof(int[]),"4\u00A05")]
    [TestCase(typeof(decimal[]),"1E2")]
    [TestCase(typeof(float[]),"1.0.0")]
    [TestCase(typeof(double[]),"2\u00853")]
    [TestCase(typeof(bool[]),"TRUE")]
    public void TheFirstBadTokenDeterminesErrorTypeAndMessage(Type type, string bad)
    {
        string input = "1\r\n\t" + new string(' ', 700) + bad + " later";
        var expected = TestRecord.Exception(() => ReaderContentConversion.ChangeType(bad, type.GetElementType()!));
        var actual = TestRecord.Exception(() => ReaderContentConversion.ChangeType(input, type));
        expected.ShouldNotBeNull();
        actual.ShouldNotBeNull();
        actual.GetType().ShouldBe(expected.GetType());
        actual.Message.ShouldBe(expected.Message);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void QNameListsResolveInSourceOrderAndStopAtTheFirstInvalidToken(bool invalid)
    {
        using var reader = new StandardXmlReader(new StringReader("<r/>"));
        var resolver = new Resolver();
        string gap = "\t\r\n" + new string(' ', 513);
        string value = "p:alpha" + gap + "local" + gap + (invalid ? "p:bad:more" : "ns:given") + gap + "q:last";
        object Parse() => reader.ParseQNameContent(value, typeof(XmlExpandedName[]), resolver);

        if (invalid)
        {
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => _ = Parse());
            NUnit.Framework.Assert.That(resolver.Prefixes, Is.EqualTo(new[] { "p", "" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            return;
        }
        var names = Parse().ShouldBeOfType<XmlExpandedName[]>();
        NUnit.Framework.Assert.That(resolver.Prefixes, Is.EqualTo(new[] { "p", "", "ns", "q" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(names.Select(n => n.Name), Is.EqualTo(new[] { "alpha", "local", "given", "last" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(names.Select(n => n.Namespace), Is.EqualTo(new[] { "urn:p", "urn:", "urn:ns", "urn:q" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase("")]
    [TestCase("local")]
    [TestCase("p:first local p:last")]
    [TestCase("p:first\u00a0local")]
    [TestCase("p:first p:bad:name p:last")]
    public void BaseReaderUsesXmlSeparatorsAndResolvesOnlyNamesBeforeAnError(string input)
    {
        string value = input.Replace(" ", "\t\r\n" + new string(' ', 513), StringComparison.Ordinal);
        var bytes = System.Text.Encoding.UTF8.GetBytes($"<r xmlns:p='urn:parent'><v>{value}</v><after/></r>");
        using var reader = new XmlByteReader(bytes);
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        var resolver = new Resolver();
        object ReadNames() => reader.ReadElementContentAs(typeof(XmlExpandedName[]), resolver);
        if (input.Contains('\u00a0') || input.Contains(":bad:", StringComparison.Ordinal))
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => _ = ReadNames());
            error.InnerException.ShouldBeOfType<FormatException>();
            string[] expected = input.Contains('\u00a0') ? [] : ["p"];
            NUnit.Framework.Assert.That(resolver.Prefixes, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Name.ShouldBe("v");
            return;
        }
        var names = ReadNames().ShouldBeOfType<XmlExpandedName[]>();
        string[] tokens = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        NUnit.Framework.Assert.That(names.Select(n => n.Name), Is.EqualTo(tokens.Select(n => n.Contains(':') ? n[2..] : n)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(names.Select(n => n.Namespace), Is.EqualTo(tokens.Select(n => n.Contains(':') ? "urn:p" : "urn:")).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(resolver.Prefixes, Is.EqualTo(tokens.Select(n => n.Contains(':') ? "p" : "")).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Name.ShouldBe("after");
    }

    private sealed class Resolver : ICoreXmlNamespaceResolver
    {
        internal List<string> Prefixes { get; } = [];
        public string? LookupNamespace(string prefix)
        {
            Prefixes.Add(prefix);
            return "urn:" + prefix;
        }
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => throw new NotSupportedException();
    }
}
