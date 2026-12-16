using System.Collections;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlListValueTests
{
    private static readonly char[] Separators = [' ', '\t', '\r', '\n'];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(257)]
    [InlineData(4097)]
    public void ListSeparatorsAreOnlyXmlWhitespace(int width)
    {
        string gap = new string(' ', width) + "\r\t\n";
        string input = gap + "first\u00A0second" + gap + "a\u0085b\u2028c" + gap + "last" + gap;
        var expected = input.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var strings = Assert.IsType<string[]>(ReaderContentConversion.ChangeType(input, typeof(string[,])));
        Assert.Equal(expected, strings, StringComparer.Ordinal);
        var objects = Assert.IsType<object[]>(ReaderContentConversion.ChangeType(input, typeof(object[])));
        Assert.Equal(expected, objects.Cast<string>(), StringComparer.Ordinal);
        objects[0] = 42;
        foreach (Type type in new[] { typeof(IEnumerable), typeof(IList), typeof(ICollection) })
        {
            var list = Assert.IsType<List<string>>(ReaderContentConversion.ChangeType(input, type));
            Assert.Equal(expected, list, StringComparer.Ordinal);
        }
        Assert.Empty(Assert.IsType<int[]>(ReaderContentConversion.ChangeType(gap, typeof(int[]))));
        Assert.NotSame(ReaderContentConversion.ChangeType(gap, typeof(object[])),
            ReaderContentConversion.ChangeType(gap, typeof(object[])));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(129)]
    [InlineData(4097)]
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
            var first = Assert.IsType<string[]>(ReaderContentConversion.ChangeType(lexical, typeof(string[])));
            var second = Assert.IsType<string[]>(ReaderContentConversion.ChangeType(lexical, typeof(string[,])));
            Assert.Equal(expected, first, StringComparer.Ordinal);
            Assert.Equal(expected, second, StringComparer.Ordinal);
            Assert.NotSame(first, second);
            if (expected.Length == 1 && expected[0].Length == lexical.Length)
                Assert.Same(lexical, first[0]);
        }
    }

    [Theory]
    [InlineData(typeof(byte[,]), "+0 255 1")]
    [InlineData(typeof(short[]), "-32768 32767")]
    [InlineData(typeof(ushort[]), "65535 +0")]
    [InlineData(typeof(int[]), "-2147483648 +2147483647")]
    [InlineData(typeof(uint[]), "+0 4294967295")]
    [InlineData(typeof(long[]), "-9223372036854775808 9223372036854775807")]
    [InlineData(typeof(ulong[]), "+0 42.9 18446744073709551615")]
    [InlineData(typeof(float[]), "-0 INF -INF NaN 1.25E2")]
    [InlineData(typeof(double[]), "-0 INF -INF NaN -1.25E-2")]
    [InlineData(typeof(decimal[]), "+1.500 0.0 -2.0000")]
    [InlineData(typeof(bool[]), "true 1 false 0")]
    public void NumericTokensKeepTheReaderLexicalContract(Type type, string text)
    {
        Type item = type.GetElementType()!;
        string[] tokens = text.Split(' ');
        string input = string.Join("\r\n\t" + new string(' ', 512), tokens);
        var values = Assert.IsAssignableFrom<Array>(ReaderContentConversion.ChangeType(input, type));
        Assert.Equal(1, values.Rank);
        Assert.Equal(tokens.Length, values.Length);
        for (int i = 0; i < tokens.Length; i++)
        {
            object expected = ReaderContentConversion.ChangeType(tokens[i], item);
            object actual = values.GetValue(i)!;
            Assert.Equal(expected, actual);
            if (expected is float f) Assert.Equal(BitConverter.SingleToInt32Bits(f), BitConverter.SingleToInt32Bits((float)actual));
            if (expected is double d) Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits((double)actual));
            if (expected is decimal number) Assert.Equal(decimal.GetBits(number), decimal.GetBits((decimal)actual));
        }
    }

    [Theory]
    [InlineData(typeof(short[]), "32768")]
    [InlineData(typeof(sbyte[]), "-129")]
    [InlineData(typeof(ushort[]), "-1")]
    [InlineData(typeof(uint[]), "4294967296")]
    [InlineData(typeof(ulong[]), "-0.9")]
    [InlineData(typeof(int[]), "4\u00A05")]
    [InlineData(typeof(decimal[]), "1E2")]
    [InlineData(typeof(float[]), "1.0.0")]
    [InlineData(typeof(double[]), "2\u00853")]
    [InlineData(typeof(bool[]), "TRUE")]
    public void TheFirstBadTokenDeterminesErrorTypeAndMessage(Type type, string bad)
    {
        string input = "1\r\n\t" + new string(' ', 700) + bad + " later";
        var expected = Xunit.Record.Exception(() => ReaderContentConversion.ChangeType(bad, type.GetElementType()!));
        var actual = Xunit.Record.Exception(() => ReaderContentConversion.ChangeType(input, type));
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected.Message, actual.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QNameListsResolveInSourceOrderAndStopAtTheFirstInvalidToken(bool invalid)
    {
        using var reader = new StandardXmlReader(new StringReader("<r/>"));
        var resolver = new Resolver();
        string gap = "\t\r\n" + new string(' ', 513);
        string value = "p:alpha" + gap + "local" + gap + (invalid ? "p:bad:more" : "ns:given") + gap + "q:last";
        object Parse() => reader.ParseQNameContent(value, typeof(XmlExpandedName[]), resolver);

        if (invalid)
        {
            Assert.Throws<FormatException>(Parse);
            Assert.Equal(new[] { "p", "" }, resolver.Prefixes, StringComparer.Ordinal);
            return;
        }
        var names = Assert.IsType<XmlExpandedName[]>(Parse());
        Assert.Equal(new[] { "p", "", "ns", "q" }, resolver.Prefixes, StringComparer.Ordinal);
        Assert.Equal(new[] { "alpha", "local", "given", "last" }, names.Select(n => n.Name), StringComparer.Ordinal);
        Assert.Equal(new[] { "urn:p", "urn:", "urn:ns", "urn:q" }, names.Select(n => n.Namespace), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("local")]
    [InlineData("p:first local p:last")]
    [InlineData("p:first\u00a0local")]
    [InlineData("p:first p:bad:name p:last")]
    public void BaseReaderUsesXmlSeparatorsAndResolvesOnlyNamesBeforeAnError(string input)
    {
        string value = input.Replace(" ", "\t\r\n" + new string(' ', 513), StringComparison.Ordinal);
        var bytes = System.Text.Encoding.UTF8.GetBytes($"<r xmlns:p='urn:parent'><v>{value}</v><after/></r>");
        using var reader = new XmlByteReader(bytes);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        var resolver = new Resolver();
        object ReadNames() => reader.ReadElementContentAs(typeof(XmlExpandedName[]), resolver);
        if (input.Contains('\u00a0') || input.Contains(":bad:", StringComparison.Ordinal))
        {
            var error = Assert.Throws<XmlProcessingException>(ReadNames);
            Assert.IsType<FormatException>(error.InnerException);
            string[] expected = input.Contains('\u00a0') ? [] : ["p"];
            Assert.Equal(expected, resolver.Prefixes, StringComparer.Ordinal);
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal("v", reader.Name);
            return;
        }
        var names = Assert.IsType<XmlExpandedName[]>(ReadNames());
        string[] tokens = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(tokens.Select(n => n.Contains(':') ? n[2..] : n), names.Select(n => n.Name), StringComparer.Ordinal);
        Assert.Equal(tokens.Select(n => n.Contains(':') ? "urn:p" : "urn:"), names.Select(n => n.Namespace), StringComparer.Ordinal);
        Assert.Equal(tokens.Select(n => n.Contains(':') ? "p" : ""), resolver.Prefixes, StringComparer.Ordinal);
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal("after", reader.Name);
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
