using System;
using System.Text;
using CoreXml.RelaxNg;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.RelaxNg.Tests;

public sealed class RelaxNgOptimizationParityTests
{
    [Test]
    public void Lazy_diagnostic_paths_preserve_sibling_indices_and_attribute_paths()
    {
        const string rnc = """
            start = element root {
              element item {
                attribute id { xsd:NCName },
                element sub { xsd:int }*
              }+
            }
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);
        const string badTextDoc = """
            <root>
              <item id="a"><sub>1</sub><sub>2</sub></item>
              <item id="b"><sub>3</sub><sub>bad</sub></item>
            </root>
            """;
        RelaxNgValidationResult badText = schema.Validate(badTextDoc);
        badText.IsValid.ShouldBeFalse();
        badText.Diagnostics.Any(d => string.Equals(d.Path, "/root[1]/item[2]/sub[2]", StringComparison.Ordinal) && d.ErrorCode == RelaxNgErrorCode.InvalidTextContent).ShouldBeTrue();

        const string badAttrDoc = """
            <root>
              <item id="a"><sub>1</sub></item>
              <item id="b"><sub>2</sub></item>
              <item id="1bad"><sub>3</sub></item>
            </root>
            """;
        RelaxNgValidationResult badAttr = schema.Validate(badAttrDoc);
        badAttr.IsValid.ShouldBeFalse();
        badAttr.Diagnostics.Any(d => string.Equals(d.Path, "/root[1]/item[3]/@id", StringComparison.Ordinal) && d.ErrorCode == RelaxNgErrorCode.InvalidAttributeValue).ShouldBeTrue();

        const string badElemDoc = """
            <root>
              <item id="a"><sub>1</sub></item>
              <item id="b"><sub>2</sub></item>
              <item id="c"><sub>3</sub></item>
              <item id="d"><extra/></item>
            </root>
            """;
        RelaxNgValidationResult badElem = schema.Validate(badElemDoc);
        badElem.IsValid.ShouldBeFalse();
        badElem.Diagnostics.Any(d => string.Equals(d.Path, "/root[1]/item[4]/extra[1]", StringComparison.Ordinal) && d.ErrorCode == RelaxNgErrorCode.UnexpectedElement).ShouldBeTrue();
    }

    [Test]
    public void Whitespace_sensitive_value_and_data_patterns_decode_text_accurately()
    {
        const string valueRng = """
            <element name="r" xmlns="http://relaxng.org/ns/structure/1.0">
              <value type="string">   </value>
            </element>
            """;
        RelaxNgSchema valueSchema = RelaxNgSchema.CompileXml(valueRng);
        valueSchema.Validate("<r>   </r>").IsValid.ShouldBeTrue();
        valueSchema.Validate("<r>  </r>").IsValid.ShouldBeFalse();

        const string minLenRng = """
            <element name="r" xmlns="http://relaxng.org/ns/structure/1.0"
                     datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes">
              <data type="string">
                <param name="minLength">3</param>
              </data>
            </element>
            """;
        RelaxNgSchema minLenSchema = RelaxNgSchema.CompileXml(minLenRng);
        minLenSchema.Validate("<r>   </r>").IsValid.ShouldBeTrue();
        minLenSchema.Validate("<r>  </r>").IsValid.ShouldBeFalse();
        minLenSchema.Validate("<r>  <!--c-->  </r>").IsValid.ShouldBeTrue();

        const string emptyElemRnc = "start = element r { empty }";
        RelaxNgSchema emptySchema = RelaxNgSchema.CompileCompact(emptyElemRnc);
        emptySchema.Validate("<r> \t\r\n </r>").IsValid.ShouldBeTrue();
        RelaxNgValidationResult badText = emptySchema.Validate("<r>nope</r>");
        badText.IsValid.ShouldBeFalse();
        badText.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.ContentNotAllowed && string.Equals(d.Path, "/r[1]", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void MaxElementTextChars_enforced_on_whitespace_and_escaped_text()
    {
        const string rnc = "start = element r { empty }";
        RelaxNgSchema emptySchema = RelaxNgSchema.CompileCompact(rnc);
        RelaxNgValidationResult wsExceeded = emptySchema.Validate("<r>      </r>", new RelaxNgValidationOptions { MaxElementTextChars = 4 });
        wsExceeded.IsValid.ShouldBeFalse();
        wsExceeded.Truncated.ShouldBeTrue();
        wsExceeded.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded).ShouldBeTrue();

        const string textRnc = "start = element r { text }";
        RelaxNgSchema textSchema = RelaxNgSchema.CompileCompact(textRnc);
        RelaxNgValidationResult escExceeded = textSchema.Validate("<r>a&#x20;b&#x20;c</r>", new RelaxNgValidationOptions { MaxElementTextChars = 4 });
        escExceeded.IsValid.ShouldBeFalse();
        escExceeded.Truncated.ShouldBeTrue();
        escExceeded.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded).ShouldBeTrue();
        textSchema.Validate("<r>a&#x20;b</r>", new RelaxNgValidationOptions { MaxElementTextChars = 4 }).IsValid.ShouldBeTrue();
    }

    [Test]
    public void CollectInfosetAnnotations_emits_defaulted_attribute_paths_with_lazy_build_path()
    {
        const string rng = """
            <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                     xmlns:a="http://relaxng.org/ns/compatibility/annotations/1.0">
              <start>
                <element name="doc">
                  <oneOrMore>
                    <element name="p">
                      <optional>
                        <attribute name="role" a:defaultValue="body"/>
                      </optional>
                      <text/>
                    </element>
                  </oneOrMore>
                </element>
              </start>
            </grammar>
            """;
        RelaxNgSchema schema = RelaxNgSchema.CompileXml(rng);
        RelaxNgValidationResult res = schema.Validate(
            "<doc><p>one</p><p role=\"lead\">two</p><p>three</p></doc>",
            new RelaxNgValidationOptions { CollectInfosetAnnotations = true });

        res.IsValid.ShouldBeTrue();
        res.DefaultedAttributes.Count.ShouldBe(2);
        res.DefaultedAttributes.Any(d => string.Equals(d.Path, "/doc[1]/p[1]", StringComparison.Ordinal) && string.Equals(d.LocalName, "role", StringComparison.Ordinal) && string.Equals(d.Value, "body", StringComparison.Ordinal)).ShouldBeTrue();
        res.DefaultedAttributes.Any(d => string.Equals(d.Path, "/doc[1]/p[3]", StringComparison.Ordinal) && string.Equals(d.LocalName, "role", StringComparison.Ordinal) && string.Equals(d.Value, "body", StringComparison.Ordinal)).ShouldBeTrue();
    }
    [TestCase("language","en",true)]
    [TestCase("language","en-US-x1234567",true)]
    [TestCase("language","en-US-x12345678",false)]
    [TestCase("language","1en",false)]
    [TestCase("language","en-",false)]
    [TestCase("dateTime","2026-12-19T24:00:00Z",true)]
    [TestCase("dateTime","2026-12-19T24:00:00.000Z",true)]
    [TestCase("dateTime","2026-12-19T24:00:00.001Z",false)]
    [TestCase("dateTime","9999-12-31T24:00:00Z",true)]
    [TestCase("dateTime","0001-01-01T00:00:00+14:00",true)]
    [TestCase("dateTime","2026-06-01T12:34:56.123456789+14:00",true)]
    [TestCase("dateTime","2026-06-01T12:34:56-14:00",true)]
    [TestCase("dateTime","2026-06-01T12:34:56+14:01",false)]
    [TestCase("dateTime","2026-06-01T12:34:56-14:01",false)]
    [TestCase("time","24:00:00",true)]
    [TestCase("time","24:00:00.0000+05:30",true)]
    [TestCase("time","24:00:00.1Z",false)]
    [TestCase("time","23:59:59.5-14:00",true)]
    [TestCase("time","25:00:00",false)]
    [TestCase("gYear","-0044",true)]
    [TestCase("gYear","12000Z",true)]
    [TestCase("gYear","99999999999999999999",true)]
    [TestCase("gYear","0000",false)]
    [TestCase("gYear","01000",false)]
    [TestCase("gYearMonth","2026-02+02:00",true)]
    [TestCase("gYearMonth","2026-13",false)]
    [TestCase("gMonthDay","--02-29",true)]
    [TestCase("gMonthDay","--02-30",false)]
    [TestCase("gMonthDay","--04-31",false)]
    [TestCase("gMonthDay","--12-31-14:00",true)]
    [TestCase("gDay","---31Z",true)]
    [TestCase("gDay","---32",false)]
    [TestCase("gMonth","--12+14:00",true)]
    [TestCase("gMonth","--00",false)]
    [TestCase("NMTOKENS","a:1 b.2 -c",true)]
    [TestCase("NMTOKENS","bad!tok",false)]
    [TestCase("IDREFS","id1 id2",true)]
    [TestCase("IDREFS","id1 1bad",false)]
    public void Xsd_span_datatype_validators_preserve_exact_semantics(string typeName, string value, bool expectedValid)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact($"start = element v {{ xsd:{typeName} }}");
        schema.Validate($"<v>{value}</v>").IsValid.ShouldBe(expectedValid);
    }

    [Test]
    public void Base64Binary_handles_whitespace_canonical_zero_bits_and_pooled_length()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact("start = element b { xsd:base64Binary }");

        schema.Validate("<b/>").IsValid.ShouldBeTrue();
        schema.Validate("<b>  TW Fu \t\n </b>").IsValid.ShouldBeTrue();
        schema.Validate("<b>AR==</b>").IsValid.ShouldBeFalse(); // non-zero trailing pad bits
        schema.Validate("<b>AQ==</b>").IsValid.ShouldBeTrue();

        byte[] payload = new byte[300];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i & 0xFF);
        string b64 = Convert.ToBase64String(payload);
        var formatted = new StringBuilder();
        for (int i = 0; i < b64.Length; i += 40)
        {
            formatted.Append(b64, i, Math.Min(40, b64.Length - i)).Append('\n');
        }
        schema.Validate($"<b>{formatted}</b>").IsValid.ShouldBeTrue();
    }

    [Test]
    public void Group_with_non_nullable_child_and_trailing_text_reports_ContentNotAllowed()
    {
        const string rnc = "start = element r { element a { empty }, text }";
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);

        RelaxNgValidationResult endRes = schema.Validate("<r>hello</r>");
        endRes.IsValid.ShouldBeFalse();
        endRes.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.ContentNotAllowed).ShouldBeTrue();
        endRes.Diagnostics.Any(d => d.Message.Contains("''", StringComparison.Ordinal)).ShouldBeFalse();

        RelaxNgValidationResult childRes = schema.Validate("<r>hello<a/></r>");
        childRes.IsValid.ShouldBeFalse();
        childRes.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.ContentNotAllowed).ShouldBeTrue();
        childRes.Diagnostics.Any(d => d.Message.Contains("''", StringComparison.Ordinal)).ShouldBeFalse();
    }
}
