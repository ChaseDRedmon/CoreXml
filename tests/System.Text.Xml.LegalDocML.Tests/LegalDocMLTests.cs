using System.Text;
using System.Text.Xml.LegalDocML;
using Xunit;

namespace SystemTextXml.LegalDocML.Tests;

public sealed class LegalDocMLTests
{
    [Fact]
    public void FrbrUri_ParsesAndFormatsWorkExpressionManifestation()
    {
        FrbrUri work = FrbrUri.Parse("/akn/us/act/2024-01-15/101");
        Assert.Equal(FrbrLevel.Work, work.Level);
        Assert.Equal("us", work.Country);
        Assert.Equal("act", work.DocType);
        Assert.Equal("2024-01-15", work.Date);
        Assert.Equal("101", work.Number);

        FrbrUri leapWork = FrbrUri.Parse("/akn/us/act/2024-02-29/1");
        Assert.Equal("2024-02-29", leapWork.Date);

        FrbrUri manif = FrbrUri.Parse("/akn/eu/directive/sub/ep/2025-05-01/42/eng@2026-01-01.xml~sec_1");
        Assert.Equal(FrbrLevel.Manifestation, manif.Level);
        Assert.Equal("sub", manif.Subtype);
        Assert.Equal("ep", manif.Actor);
        Assert.Equal("eng", manif.Language);
        Assert.Equal("2026-01-01", manif.Version);
        Assert.Equal("xml", manif.Format);
        Assert.Equal("sec_1", manif.Fragment);
        Assert.Equal("/akn/eu/directive/sub/ep/2025-05-01/42", manif.ToWorkUri().FormatUri());
        Assert.Equal("/akn/eu/directive/sub/ep/2025-05-01/42/eng@2026-01-01.xml~sec_1", manif.FormatUri());
    }

    [Theory]
    [InlineData("http://example.com/akn/us/act/2024/1")]
    [InlineData("file:///etc/passwd")]
    [InlineData("/akn/us/act/../2024/1")]
    [InlineData("/akn/us/act/2024-99-99/1")]
    [InlineData("/akn/us/act/2025-02-29/1")]
    [InlineData("/akn/us/act/2024-01-15Z/1")]
    [InlineData("/akn/us/act/2024/1/en@2024")]
    [InlineData("/akn/us/act/2024/1\n")]
    [InlineData("/akn/us/act/2024/1/eng@2025.xml~sec$bad")]
    [InlineData("/akn/us/act/2024/1/eng@2025.xml~../x")]
    public void FrbrUri_RejectsInvalidOrExternalUris(string input)
    {
        Assert.False(FrbrUri.TryParse(input, out _));
    }

    [Fact]
    public void AkomaNtosoDocument_PreservesMixedContentAndEvaluatesTemporalAmendments()
    {
        const string akn = """
            <akomaNtoso xmlns="http://docs.oasis-open.org/legaldocml/ns/akn/3.0">
              <act name="example">
                <meta>
                  <identification>
                    <FRBRWork><FRBRuri value="/akn/us/act/2024-01-15/101"/></FRBRWork>
                    <FRBRExpression><FRBRuri value="/akn/us/act/2024-01-15/101/eng@2026-01-01"/></FRBRExpression>
                    <FRBRManifestation><FRBRuri value="/akn/us/act/2024-01-15/101/eng@2026-01-01.xml"/></FRBRManifestation>
                  </identification>
                  <lifecycle>
                    <eventRef eId="evt_1" date="2026-01-01" source="#a"/>
                  </lifecycle>
                  <temporalData>
                    <temporalGroup eId="tmp_1"><timeInterval start="#evt_1"/></temporalGroup>
                  </temporalData>
                </meta>
                <body>
                  <section eId="sec_1">
                    <num>1.</num>
                    <heading>Duties</heading>
                    <content>
                      <p>The agency <del eId="d1" period="#tmp_1">may</del><ins eId="i1" period="#tmp_1" href="/akn/us/act/2025-12-01/999">shall</ins> publish <ref href="/akn/us/act/2020/5">records</ref>.</p>
                    </content>
                  </section>
                </body>
              </act>
            </akomaNtoso>
            """;

        AkomaNtosoDocument doc = AkomaNtosoDocument.Parse(akn);
        Assert.True(doc.IsValid, string.Join("; ", doc.Diagnostics));
        Assert.Equal("act", doc.DocumentType);
        Assert.Equal(2, doc.Amendments.Count);
        Assert.Equal("The agency may publish records.", doc.EvaluateAsOf(new DateOnly(2025, 12, 31))["sec_1"]);
        Assert.Equal("The agency shall publish records.", doc.EvaluateAsOf(new DateOnly(2026, 1, 1))["sec_1"]);
    }

    [Fact]
    public void AkomaNtosoRedliner_PreservesUntouchedBytesAndRejectsDuplicateTargets()
    {
        const string input = "<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep comment --><akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"sec_1\"><content><p eId=\"p_1\">Old text</p></content></section><section eId=\"sec_2\" keep='yes'/></body></act></akomaNtoso>";
        string patched = AkomaNtosoRedliner.ApplyAmendmentsToString(
            input,
            [new AkomaNtosoAmendmentEdit("p_1", "chg_1", TemporalAmendmentKind.Substitution, "Old", "New & Improved", new DateOnly(2026, 6, 1))]);

        Assert.StartsWith("<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep comment -->", patched, StringComparison.Ordinal);
        Assert.Contains("keep='yes'", patched, StringComparison.Ordinal);
        Assert.Contains("status=\"amended\"", patched, StringComparison.Ordinal);
        Assert.Contains("<del eId=\"chg_1_del\" period=\"#2026-06-01\">Old</del>", patched, StringComparison.Ordinal);
        Assert.Contains("<ins eId=\"chg_1_ins\" period=\"#2026-06-01\">New &amp; Improved</ins>", patched, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => AkomaNtosoRedliner.ApplyAmendments(
            Encoding.UTF8.GetBytes(input),
            [
                new AkomaNtosoAmendmentEdit("p_1", "c1", TemporalAmendmentKind.Insertion, null, "A"),
                new AkomaNtosoAmendmentEdit("p_1", "c2", TemporalAmendmentKind.Insertion, null, "B"),
            ]));
    }

    [Fact]
    public void LegalDocML_RefusesDtdAndXxe()
    {
        const string xxe = "<!DOCTYPE akomaNtoso [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><akomaNtoso>&e;</akomaNtoso>";
        AkomaNtosoDocument doc = AkomaNtosoDocument.Parse(xxe);
        Assert.False(doc.IsValid);
        Assert.Contains(doc.Diagnostics, d => string.Equals(d.Code, "AKN-DTD-PROHIBITED", StringComparison.Ordinal));
        Assert.ThrowsAny<Exception>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(xxe), new AkomaNtosoAmendmentEdit("p_1", "c1", TemporalAmendmentKind.Repeal, null, null)));
        const string aknDupEid = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"dup\"/><section eId=\"dup\"/></body></act></akomaNtoso>";
        Assert.Throws<InvalidOperationException>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(aknDupEid), new AkomaNtosoAmendmentEdit("dup", "c1", TemporalAmendmentKind.Repeal, null, null)));
        const string aknValid = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"s1\"><content><p eId=\"p1\">ok</p></content></section></body></act></akomaNtoso>";
        Assert.Throws<ArgumentException>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(aknValid), new AkomaNtosoAmendmentEdit("p1", "c1", TemporalAmendmentKind.Insertion, null, "bad\x01text")));
        Assert.Throws<ArgumentException>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(aknValid), new AkomaNtosoAmendmentEdit("p1", "bad\x01id", TemporalAmendmentKind.Insertion, null, "ok")));
    }

    [Fact]
    public void AkomaNtosoRedliner_AutoEscapesAndResistsInjection()
    {
        const string input = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"s1\"><content><p eId=\"p1\">old</p></content></section></body></act></akomaNtoso>";
        string patched = AkomaNtosoRedliner.ApplyAmendmentsToString(
            input,
            [new AkomaNtosoAmendmentEdit("p1", "c\"<>&1", TemporalAmendmentKind.Substitution, "", "new <tag attr=\"x\"/> & 'y'")]);

        Assert.Contains("<del eId=\"c&quot;&lt;&gt;&amp;1_del\"></del>", patched, StringComparison.Ordinal);
        Assert.Contains("<ins eId=\"c&quot;&lt;&gt;&amp;1_ins\">new &lt;tag attr=\"x\"/&gt; &amp; 'y'</ins>", patched, StringComparison.Ordinal);
        AkomaNtosoDocument reparsed = AkomaNtosoDocument.Parse(patched);
        Assert.True(reparsed.IsValid, string.Join("; ", reparsed.Diagnostics));
    }
}
