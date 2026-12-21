using System;
using System.Text;
using System.Text.Xml.RelaxNg;
using Xunit;

namespace SystemTextXml.RelaxNg.Tests;

public sealed class RelaxNgOptimizationParityTests
{
    [Fact]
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
        Assert.False(badText.IsValid);
        Assert.Contains(badText.Diagnostics, d => string.Equals(d.Path, "/root[1]/item[2]/sub[2]", StringComparison.Ordinal) && d.ErrorCode == RelaxNgErrorCode.InvalidTextContent);

        const string badAttrDoc = """
            <root>
              <item id="a"><sub>1</sub></item>
              <item id="b"><sub>2</sub></item>
              <item id="1bad"><sub>3</sub></item>
            </root>
            """;
        RelaxNgValidationResult badAttr = schema.Validate(badAttrDoc);
        Assert.False(badAttr.IsValid);
        Assert.Contains(badAttr.Diagnostics, d => string.Equals(d.Path, "/root[1]/item[3]/@id", StringComparison.Ordinal) && d.ErrorCode == RelaxNgErrorCode.InvalidAttributeValue);

        const string badElemDoc = """
            <root>
              <item id="a"><sub>1</sub></item>
              <item id="b"><sub>2</sub></item>
              <item id="c"><sub>3</sub></item>
              <item id="d"><extra/></item>
            </root>
            """;
        RelaxNgValidationResult badElem = schema.Validate(badElemDoc);
        Assert.False(badElem.IsValid);
        Assert.Contains(badElem.Diagnostics, d => string.Equals(d.Path, "/root[1]/item[4]/extra[1]", StringComparison.Ordinal) && d.ErrorCode == RelaxNgErrorCode.UnexpectedElement);
    }

    [Fact]
    public void Whitespace_sensitive_value_and_data_patterns_decode_text_accurately()
    {
        const string valueRng = """
            <element name="r" xmlns="http://relaxng.org/ns/structure/1.0">
              <value type="string">   </value>
            </element>
            """;
        RelaxNgSchema valueSchema = RelaxNgSchema.CompileXml(valueRng);
        Assert.True(valueSchema.Validate("<r>   </r>").IsValid);
        Assert.False(valueSchema.Validate("<r>  </r>").IsValid);

        const string minLenRng = """
            <element name="r" xmlns="http://relaxng.org/ns/structure/1.0"
                     datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes">
              <data type="string">
                <param name="minLength">3</param>
              </data>
            </element>
            """;
        RelaxNgSchema minLenSchema = RelaxNgSchema.CompileXml(minLenRng);
        Assert.True(minLenSchema.Validate("<r>   </r>").IsValid);
        Assert.False(minLenSchema.Validate("<r>  </r>").IsValid);
        Assert.True(minLenSchema.Validate("<r>  <!--c-->  </r>").IsValid);

        const string emptyElemRnc = "start = element r { empty }";
        RelaxNgSchema emptySchema = RelaxNgSchema.CompileCompact(emptyElemRnc);
        Assert.True(emptySchema.Validate("<r> \t\r\n </r>").IsValid);
        RelaxNgValidationResult badText = emptySchema.Validate("<r>nope</r>");
        Assert.False(badText.IsValid);
        Assert.Contains(badText.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.ContentNotAllowed && string.Equals(d.Path, "/r[1]", StringComparison.Ordinal));
    }

    [Fact]
    public void MaxElementTextChars_enforced_on_whitespace_and_escaped_text()
    {
        const string rnc = "start = element r { empty }";
        RelaxNgSchema emptySchema = RelaxNgSchema.CompileCompact(rnc);
        RelaxNgValidationResult wsExceeded = emptySchema.Validate("<r>      </r>", new RelaxNgValidationOptions { MaxElementTextChars = 4 });
        Assert.False(wsExceeded.IsValid);
        Assert.True(wsExceeded.Truncated);
        Assert.Contains(wsExceeded.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded);

        const string textRnc = "start = element r { text }";
        RelaxNgSchema textSchema = RelaxNgSchema.CompileCompact(textRnc);
        RelaxNgValidationResult escExceeded = textSchema.Validate("<r>a&#x20;b&#x20;c</r>", new RelaxNgValidationOptions { MaxElementTextChars = 4 });
        Assert.False(escExceeded.IsValid);
        Assert.True(escExceeded.Truncated);
        Assert.Contains(escExceeded.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded);
        Assert.True(textSchema.Validate("<r>a&#x20;b</r>", new RelaxNgValidationOptions { MaxElementTextChars = 4 }).IsValid);
    }

    [Fact]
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

        Assert.True(res.IsValid);
        Assert.Equal(2, res.DefaultedAttributes.Count);
        Assert.Contains(res.DefaultedAttributes, d => string.Equals(d.Path, "/doc[1]/p[1]", StringComparison.Ordinal) && string.Equals(d.LocalName, "role", StringComparison.Ordinal) && string.Equals(d.Value, "body", StringComparison.Ordinal));
        Assert.Contains(res.DefaultedAttributes, d => string.Equals(d.Path, "/doc[1]/p[3]", StringComparison.Ordinal) && string.Equals(d.LocalName, "role", StringComparison.Ordinal) && string.Equals(d.Value, "body", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("language", "en", true)]
    [InlineData("language", "en-US-x1234567", true)]
    [InlineData("language", "en-US-x12345678", false)]
    [InlineData("language", "1en", false)]
    [InlineData("language", "en-", false)]
    [InlineData("dateTime", "2026-12-19T24:00:00Z", true)]
    [InlineData("dateTime", "2026-12-19T24:00:00.000Z", true)]
    [InlineData("dateTime", "2026-12-19T24:00:00.001Z", false)]
    [InlineData("dateTime", "9999-12-31T24:00:00Z", false)]
    [InlineData("dateTime", "0001-01-01T00:00:00+14:00", false)]
    [InlineData("dateTime", "2026-06-01T12:34:56.123456789+14:00", true)]
    [InlineData("dateTime", "2026-06-01T12:34:56-14:00", true)]
    [InlineData("dateTime", "2026-06-01T12:34:56+14:01", false)]
    [InlineData("dateTime", "2026-06-01T12:34:56-14:01", false)]
    [InlineData("time", "24:00:00", true)]
    [InlineData("time", "24:00:00.0000+05:30", true)]
    [InlineData("time", "24:00:00.1Z", false)]
    [InlineData("time", "23:59:59.5-14:00", true)]
    [InlineData("time", "25:00:00", false)]
    [InlineData("gYear", "-0044", true)]
    [InlineData("gYear", "12000Z", true)]
    [InlineData("gYear", "99999999999999999999", true)]
    [InlineData("gYear", "0000", false)]
    [InlineData("gYear", "01000", false)]
    [InlineData("gYearMonth", "2026-02+02:00", true)]
    [InlineData("gYearMonth", "2026-13", false)]
    [InlineData("gMonthDay", "--02-29", true)]
    [InlineData("gMonthDay", "--02-30", false)]
    [InlineData("gMonthDay", "--04-31", false)]
    [InlineData("gMonthDay", "--12-31-14:00", true)]
    [InlineData("gDay", "---31Z", true)]
    [InlineData("gDay", "---32", false)]
    [InlineData("gMonth", "--12+14:00", true)]
    [InlineData("gMonth", "--00", false)]
    [InlineData("NMTOKENS", "a:1 b.2 -c", true)]
    [InlineData("NMTOKENS", "bad!tok", false)]
    [InlineData("IDREFS", "id1 id2", true)]
    [InlineData("IDREFS", "id1 1bad", false)]
    public void Xsd_span_datatype_validators_preserve_exact_semantics(string typeName, string value, bool expectedValid)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact($"start = element v {{ xsd:{typeName} }}");
        Assert.Equal(expectedValid, schema.Validate($"<v>{value}</v>").IsValid);
    }

    [Fact]
    public void Base64Binary_handles_whitespace_canonical_zero_bits_and_pooled_length()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact("start = element b { xsd:base64Binary }");

        Assert.True(schema.Validate("<b/>").IsValid);
        Assert.True(schema.Validate("<b>  TW Fu \t\n </b>").IsValid);
        Assert.False(schema.Validate("<b>AR==</b>").IsValid); // non-zero trailing pad bits
        Assert.True(schema.Validate("<b>AQ==</b>").IsValid);

        byte[] payload = new byte[300];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i & 0xFF);
        string b64 = Convert.ToBase64String(payload);
        var formatted = new StringBuilder();
        for (int i = 0; i < b64.Length; i += 40)
        {
            formatted.Append(b64, i, Math.Min(40, b64.Length - i)).Append('\n');
        }
        Assert.True(schema.Validate($"<b>{formatted}</b>").IsValid);
    }

    [Fact]
    public void Group_with_non_nullable_child_and_trailing_text_reports_ContentNotAllowed()
    {
        const string rnc = "start = element r { element a { empty }, text }";
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);

        RelaxNgValidationResult endRes = schema.Validate("<r>hello</r>");
        Assert.False(endRes.IsValid);
        Assert.Contains(endRes.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.ContentNotAllowed);
        Assert.DoesNotContain(endRes.Diagnostics, d => d.Message.Contains("''", StringComparison.Ordinal));

        RelaxNgValidationResult childRes = schema.Validate("<r>hello<a/></r>");
        Assert.False(childRes.IsValid);
        Assert.Contains(childRes.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.ContentNotAllowed);
        Assert.DoesNotContain(childRes.Diagnostics, d => d.Message.Contains("''", StringComparison.Ordinal));
    }
}
