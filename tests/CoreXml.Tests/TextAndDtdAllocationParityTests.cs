using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class TextAndDtdAllocationParityTests
{
    [Flags]
    private enum Access { Read = 1, Write = 2 }

    [Test]
    public void Flags_preserve_unicode_whitespace_and_first_unknown_token()
    {
        Scalar.ParseEnum(" Read\u00a0Write\u2003Read ", typeof(Access)).ShouldBe(Access.Read | Access.Write);
        Scalar.ParseEnum("\u00a0\u2003", typeof(Access)).ShouldBe((Access)0);
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Scalar.ParseEnum("Read\u00a0Bad Next", typeof(Access)));
        error.Message.ShouldContain("Instance validation error: XML value is not a valid value for",Shouldly.Case.Sensitive);
        error.Message.ShouldNotContain("Bad",Shouldly.Case.Sensitive);
    }
    [TestCase(0,"2024-02-29T11:10:09.12Z")]
    [TestCase(840,"2024-02-29T11:10:09.12+14:00")]
    [TestCase(-840,"2024-02-29T11:10:09.12-14:00")]
    public async Task Scalar_attribute_and_generated_element_writes_agree_on_literal_bytes(int minutes, string calendar)
    {
        var value = new TimedReading
        {
            Stamp = new DateTimeOffset(2024, 2, 29, 11, 10, 9, 120, TimeSpan.FromMinutes(minutes)),
            Elapsed = TimeSpan.MinValue
        };
        byte[] expected = Encoding.UTF8.GetBytes("<reading stamp=\"" + calendar + "\"><elapsed>-P10675199DT2H48M5.4775808S</elapsed></reading>");
        XmlSerializer.SerializeToUtf8Bytes(value).ShouldBe(expected);
        XmlSerializer.SerializeToUtf8Bytes(value, TimedReadingContext.Default).ShouldBe(expected);
        using var output = new MemoryStream();
        await XmlSerializer.SerializeAsync(output, value, TimedReadingContext.Default);
        output.ToArray().ShouldBe(expected);
    }

    [Test]
    public void Long_names_keep_exact_escapes_and_report_the_first_invalid_position()
    {
        string prefix = new('A', 1024);
        XmlNameCharacters.EncodeLocalName(prefix).ShouldBeSameAs(prefix);
        XmlNameCharacters.EncodeLocalName(prefix + ":😀_x0020_\ud800").ShouldBe(prefix + "_x003A__x0001F600__x005F_x0020__xD800_");
        XmlNameValidation.VerifyFourthEditionNCName(prefix + "Étude");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlNameValidation.VerifyFourthEditionNCName(prefix + "É:")).LinePosition.ShouldBe(prefix.Length + 2);
    }
    [TestCase(631,true)]
    [TestCase(632,false)]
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
        validator.IsComplete.ShouldBe(complete);
        validator.FirstDiagnostic.ShouldBeNull();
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
