using System.Globalization;
using System.Reflection;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

// Public exception values only; no XML inputs or processing routes.
public sealed class OwnedProcessingExceptionTests
{
    [Fact]
    public void Null_message_has_stable_default_and_empty_message_stays_empty()
    {
        var error = new XmlProcessingException(null);
        Assert.Equal("An XML error has occurred.", error.Message);
        Assert.Equal(0, error.LineNumber);
        Assert.Equal(0, error.LinePosition);
        Assert.Null(error.SourceUri);
        Assert.Null(error.InnerException);
        Assert.Equal("", new XmlProcessingException("").Message);
    }

    [Theory]
    [InlineData(0, 9, "ordinary diagnostic")]
    [InlineData(12, 34, "ordinary diagnostic Line 12, position 34.")]
    [InlineData(-12, -34, "ordinary diagnostic Line -12, position -34.")]
    public void Line_suffix_is_invariant_and_only_depends_on_nonzero_line(int line, int column, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = culture;
            var error = new XmlProcessingException("ordinary diagnostic", lineNumber: line, linePosition: column);
            Assert.Equal(expected, error.Message);
            Assert.Equal(line, error.LineNumber);
            Assert.Equal(column, error.LinePosition);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Raw_input_display_inner_identity_and_source_are_separate()
    {
        const string raw = "ordinary diagnostic";
        var inner = new InvalidOperationException("ordinary inner diagnostic");
        var error = new XmlProcessingException(raw, inner, 2, 3, "ordinary-source");
        Assert.Equal("ordinary diagnostic", raw);
        Assert.Equal("ordinary diagnostic Line 2, position 3.", error.Message);
        Assert.Same(inner, error.InnerException);
        Assert.Same(inner, error.GetBaseException());
        Assert.Equal("ordinary inner diagnostic", inner.Message);
        error.Source = "ordinary-origin";
        Assert.Equal("ordinary-origin", error.Source);
        Assert.Equal("ordinary-source", error.SourceUri);
        Assert.Equal(2, error.LineNumber);
        Assert.Equal(3, error.LinePosition);
        Assert.Equal(unchecked((int)0x80131940), error.HResult);
        Assert.Contains(error.Message, error.ToString());
        Assert.Contains(inner.Message, error.ToString());
        Assert.Equal("An XML error has occurred. Line 2, position 3.",
            new XmlProcessingException(null, null, 2, 3).Message);
    }

    [Fact]
    public void Public_contract_has_owned_base_and_immutable_coordinates_without_framework_types()
    {
        var type = typeof(XmlProcessingException);
        Assert.True(type.IsPublic);
        Assert.Equal(typeof(Exception), type.BaseType);
        Assert.Equal("System.Text.Xml.XmlProcessingException", type.FullName);
        Assert.Same(typeof(XmlSerializerOptions).Assembly, type.Assembly);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Equal(new[] { "FailureKind", "LineNumber", "LinePosition", "SourceUri" },
            properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var property in properties)
        {
            Assert.True(property.GetMethod!.IsPublic);
            Assert.Null(property.GetSetMethod(nonPublic: true));
            Assert.Empty(property.GetIndexParameters());
            Assert.Equal(property.Name switch
            {
                "FailureKind" => typeof(XmlProcessingFailureKind),
                "SourceUri" => typeof(string),
                _ => typeof(int)
            }, property.PropertyType);
        }
        var constructors = type.GetConstructors();
        Assert.Equal(2, constructors.Length);
        Assert.Contains(constructors, c => c.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(string), typeof(Exception), typeof(int), typeof(int), typeof(string)]));
        Assert.Contains(constructors, c => c.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(string), typeof(XmlProcessingFailureKind), typeof(Exception), typeof(int), typeof(int), typeof(string)]));
    }
}
