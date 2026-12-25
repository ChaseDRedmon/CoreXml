using System.Text.RegularExpressions;
using CoreXml.Schema;
using Xunit;

namespace CoreXml.Schema.Tests;

public sealed class Low2SchemaRegexTimeoutTests
{
    [Fact]
    public void Compile_RejectsInfiniteZeroNegativeAndExcessiveMatchTimeouts()
    {
        TimeSpan[] invalidTimeouts =
        [
            Regex.InfiniteMatchTimeout,
            Timeout.InfiniteTimeSpan,
            TimeSpan.Zero,
            default,
            TimeSpan.FromMilliseconds(-1),
            TimeSpan.FromMilliseconds(-2),
            TimeSpan.FromSeconds(-1),
            TimeSpan.MinValue,
            TimeSpan.FromMilliseconds(10_001),
            TimeSpan.FromSeconds(11),
            TimeSpan.FromHours(1),
            TimeSpan.MaxValue,
        ];

        foreach (TimeSpan timeout in invalidTimeouts)
        {
            ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
                XmlSchemaRegex.Compile("[a-z]+", matchTimeout: timeout));
            Assert.Equal("matchTimeout", ex.ParamName);
        }
    }

    [Fact]
    public void Compile_AcceptsNullDefaultAndBoundedPositiveTimeoutsUpToTenSeconds()
    {
        Regex defaultRx = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: null);
        Assert.Equal(TimeSpan.FromMilliseconds(250), defaultRx.MatchTimeout);
        Assert.Equal(RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, defaultRx.Options);
        Assert.Matches(defaultRx, "hello");

        Regex minRx = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.FromMilliseconds(1));
        Assert.Equal(TimeSpan.FromMilliseconds(1), minRx.MatchTimeout);

        Regex maxRx = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(10), maxRx.MatchTimeout);
        Assert.Matches(maxRx, "world");
    }

    [Fact]
    public void CompilationOptions_RejectsInfiniteAndExcessiveRegexMatchTimeout()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="root" type="xs:string"/>
            </xs:schema>
            """;

        Assert.Throws<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(xsd, new XmlSchemaCompilationOptions { RegexMatchTimeout = Regex.InfiniteMatchTimeout }));

        Assert.Throws<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(xsd, new XmlSchemaCompilationOptions { RegexMatchTimeout = TimeSpan.FromSeconds(11) }));

        XmlCompiledSchema valid = XmlCompiledSchema.Compile(xsd, new XmlSchemaCompilationOptions { RegexMatchTimeout = TimeSpan.FromSeconds(10) });
        Assert.NotNull(valid);
    }
}
