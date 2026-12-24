using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed class TextAndDtdAllocationParityTests
{
    [Flags]
    private enum Access { Read = 1, Write = 2 }

    [Fact]
    public void Flags_preserve_unicode_whitespace_and_first_unknown_token()
    {
        Assert.Equal(Access.Read | Access.Write, Scalar.ParseEnum(" Read\u00a0Write\u2003Read ", typeof(Access)));
        Assert.Equal((Access)0, Scalar.ParseEnum("\u00a0\u2003", typeof(Access)));
        var error = Assert.Throws<InvalidOperationException>(() => Scalar.ParseEnum("Read\u00a0Bad Next", typeof(Access)));
        Assert.Contains("Instance validation error: XML value is not a valid value for", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Bad", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "2024-02-29T11:10:09.12Z")]
    [InlineData(840, "2024-02-29T11:10:09.12+14:00")]
    [InlineData(-840, "2024-02-29T11:10:09.12-14:00")]
    public async Task Scalar_attribute_and_generated_element_writes_agree_on_literal_bytes(int minutes, string calendar)
    {
        var value = new TimedReading
        {
            Stamp = new DateTimeOffset(2024, 2, 29, 11, 10, 9, 120, TimeSpan.FromMinutes(minutes)),
            Elapsed = TimeSpan.MinValue
        };
        byte[] expected = Encoding.UTF8.GetBytes("<reading stamp=\"" + calendar + "\"><elapsed>-P10675199DT2H48M5.4775808S</elapsed></reading>");
        Assert.Equal(expected, XmlSerializer.SerializeToUtf8Bytes(value));
        Assert.Equal(expected, XmlSerializer.SerializeToUtf8Bytes(value, TimedReadingContext.Default));
        using var output = new MemoryStream();
        await XmlSerializer.SerializeAsync(output, value, TimedReadingContext.Default);
        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void Long_names_keep_exact_escapes_and_report_the_first_invalid_position()
    {
        string prefix = new('A', 1024);
        Assert.Same(prefix, XmlNameCharacters.EncodeLocalName(prefix));
        Assert.Equal(prefix + "_x003A__x0001F600__x005F_x0020__xD800_",
            XmlNameCharacters.EncodeLocalName(prefix + ":😀_x0020_\ud800"));
        XmlNameValidation.VerifyFourthEditionNCName(prefix + "Étude");
        Assert.Equal(prefix.Length + 2, Assert.Throws<XmlProcessingException>(() =>
            XmlNameValidation.VerifyFourthEditionNCName(prefix + "É:")).LinePosition);
    }

    [Theory]
    [InlineData(631, true)]
    [InlineData(632, false)]
    public void Ordinary_declaration_groups_charge_each_prior_binding(int padding, bool complete)
    {
        // A synthetic complete model isolates the validator's 1 Mi-unit work budget from the
        // scanner's separate, smaller declaration-evidence budget.
        var evidence = new DtdValidationEvidence();
        var attributes = new Dictionary<(string, string), DtdAttributeDefinition>();
        var origin = new DeclarationOrigin(new SourceLocation("fixture", 1, 1, 0), false);
        for (int i = 0; i < 1442; i++)
        {
            string name = "a" + i.ToString(CultureInfo.InvariantCulture);
            if (i == 1441) name += new string('x', padding);
            var declaration = new DtdAttributeDefinition("r", name, DtdAttributeType.CData, DtdDefaultKind.Implied, null, [], origin);
            attributes.Add(("r", name), declaration);
            evidence.Add(new DtdAttributeDeclarationEvidence("r", name, declaration.Type, declaration.DefaultKind, null, null, [], true, origin.Location));
        }
        // Without the padding, sum(i + 1 + elementName.Length + name.Length) is 1,047,945.
        var model = new DtdModel([], attributes, new(StringComparer.Ordinal), new(StringComparer.Ordinal), false, evidence);
        var validator = new DtdAttributeValidator(model, standalone: false, standaloneEntityOriginChecks: false);
        Assert.Equal(complete, validator.IsComplete);
        Assert.Null(validator.FirstDiagnostic);
    }
}

[XmlRoot("reading")]
public sealed class TimedReading
{
    [XmlAttribute("stamp")] public DateTimeOffset Stamp { get; set; }
    [XmlElement("elapsed")] public TimeSpan Elapsed { get; set; }
}

[XmlSerializable(typeof(TimedReading))]
public partial class TimedReadingContext : XmlSerializerContext { }
