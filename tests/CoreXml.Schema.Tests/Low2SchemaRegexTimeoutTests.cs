using System.Text.RegularExpressions;
using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class Low2SchemaRegexTimeoutTests
{
    [Test]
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
            ArgumentOutOfRangeException ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
                XmlSchemaRegex.Compile("[a-z]+", matchTimeout: timeout));
            ex.ParamName.ShouldBe("matchTimeout");
        }
    }

    [Test]
    public void Compile_AcceptsNullDefaultAndBoundedPositiveTimeoutsUpToTenSeconds()
    {
        Regex defaultRx = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: null);
        defaultRx.MatchTimeout.ShouldBe(TimeSpan.FromMilliseconds(250));
        defaultRx.Options.ShouldBe(RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
        defaultRx.IsMatch("hello").ShouldBeTrue();

        Regex minRx = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.FromMilliseconds(1));
        minRx.MatchTimeout.ShouldBe(TimeSpan.FromMilliseconds(1));

        Regex maxRx = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.FromSeconds(10));
        maxRx.MatchTimeout.ShouldBe(TimeSpan.FromSeconds(10));
        maxRx.IsMatch("world").ShouldBeTrue();
    }

    [Test]
    public void CompilationOptions_RejectsInfiniteAndExcessiveRegexMatchTimeout()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="root" type="xs:string"/>
            </xs:schema>
            """;

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(xsd, new XmlSchemaCompilationOptions { RegexMatchTimeout = Regex.InfiniteMatchTimeout }));

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(xsd, new XmlSchemaCompilationOptions { RegexMatchTimeout = TimeSpan.FromSeconds(11) }));

        XmlCompiledSchema valid = XmlCompiledSchema.Compile(xsd, new XmlSchemaCompilationOptions { RegexMatchTimeout = TimeSpan.FromSeconds(10) });
        valid.ShouldNotBeNull();
    }
}
