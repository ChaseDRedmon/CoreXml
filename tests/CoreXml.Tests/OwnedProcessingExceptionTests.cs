using System.Globalization;
using System.Reflection;
using CoreXml;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Public exception values only; no XML inputs or processing routes.
public sealed class OwnedProcessingExceptionTests
{
    [Test]
    public void Null_message_has_stable_default_and_empty_message_stays_empty()
    {
        var error = new XmlProcessingException(null);
        error.Message.ShouldBe("An XML error has occurred.");
        error.LineNumber.ShouldBe(0);
        error.LinePosition.ShouldBe(0);
        error.SourceUri.ShouldBeNull();
        error.InnerException.ShouldBeNull();
        new XmlProcessingException("").Message.ShouldBe("");
    }
    [TestCase(0,9,"ordinary diagnostic")]
    [TestCase(12,34,"ordinary diagnostic Line 12, position 34.")]
    [TestCase(-12,-34,"ordinary diagnostic Line -12, position -34.")]
    public void Line_suffix_is_invariant_and_only_depends_on_nonzero_line(int line, int column, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = culture;
            var error = new XmlProcessingException("ordinary diagnostic", lineNumber: line, linePosition: column);
            error.Message.ShouldBe(expected);
            error.LineNumber.ShouldBe(line);
            error.LinePosition.ShouldBe(column);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void Raw_input_display_inner_identity_and_source_are_separate()
    {
        const string raw = "ordinary diagnostic";
        var inner = new InvalidOperationException("ordinary inner diagnostic");
        var error = new XmlProcessingException(raw, inner, 2, 3, "ordinary-source");
        raw.ShouldBe("ordinary diagnostic");
        error.Message.ShouldBe("ordinary diagnostic Line 2, position 3.");
        error.InnerException.ShouldBeSameAs(inner);
        error.GetBaseException().ShouldBeSameAs(inner);
        inner.Message.ShouldBe("ordinary inner diagnostic");
        error.Source = "ordinary-origin";
        error.Source.ShouldBe("ordinary-origin");
        error.SourceUri.ShouldBe("ordinary-source");
        error.LineNumber.ShouldBe(2);
        error.LinePosition.ShouldBe(3);
        error.HResult.ShouldBe(unchecked((int)0x80131940));
        error.ToString().ShouldContain(error.Message,Shouldly.Case.Sensitive);
        error.ToString().ShouldContain(inner.Message,Shouldly.Case.Sensitive);
        new XmlProcessingException(null, null, 2, 3).Message.ShouldBe("An XML error has occurred. Line 2, position 3.");
    }

    [Test]
    public void Public_contract_has_owned_base_and_immutable_coordinates_without_framework_types()
    {
        var type = typeof(XmlProcessingException);
        type.IsPublic.ShouldBeTrue();
        type.BaseType.ShouldBe(typeof(Exception));
        type.FullName.ShouldBe("CoreXml.XmlProcessingException");
        type.Assembly.ShouldBeSameAs(typeof(XmlSerializerOptions).Assembly);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        NUnit.Framework.Assert.That(properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "FailureKind", "LineNumber", "LinePosition", "SourceUri" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        foreach (var property in properties)
        {
            property.GetMethod!.IsPublic.ShouldBeTrue();
            property.GetSetMethod(nonPublic: true).ShouldBeNull();
            property.GetIndexParameters().ShouldBeEmpty();
            property.PropertyType.ShouldBe(property.Name switch
            {
                "FailureKind" => typeof(XmlProcessingFailureKind),
                "SourceUri" => typeof(string),
                _ => typeof(int)
            });
        }
        var constructors = type.GetConstructors();
        constructors.Length.ShouldBe(2);
        constructors.Any(c => c.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(string), typeof(Exception), typeof(int), typeof(int), typeof(string)])).ShouldBeTrue();
        constructors.Any(c => c.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(string), typeof(XmlProcessingFailureKind), typeof(Exception), typeof(int), typeof(int), typeof(string)])).ShouldBeTrue();
    }
}
