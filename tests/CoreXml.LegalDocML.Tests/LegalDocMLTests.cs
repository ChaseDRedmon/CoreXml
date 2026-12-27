using System.Text;
using CoreXml.LegalDocML;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.LegalDocML.Tests;

public sealed class LegalDocMLTests
{
    [Test]
    public void FrbrUri_ParsesAndFormatsWorkExpressionManifestation()
    {
        FrbrUri work = FrbrUri.Parse("/akn/us/act/2024-01-15/101");
        work.Level.ShouldBe(FrbrLevel.Work);
        work.Country.ShouldBe("us");
        work.DocType.ShouldBe("act");
        work.Date.ShouldBe("2024-01-15");
        work.Number.ShouldBe("101");

        FrbrUri leapWork = FrbrUri.Parse("/akn/us/act/2024-02-29/1");
        leapWork.Date.ShouldBe("2024-02-29");

        FrbrUri manif = FrbrUri.Parse("/akn/eu/directive/sub/ep/2025-05-01/42/eng@2026-01-01.xml~sec_1");
        manif.Level.ShouldBe(FrbrLevel.Manifestation);
        manif.Subtype.ShouldBe("sub");
        manif.Actor.ShouldBe("ep");
        manif.Language.ShouldBe("eng");
        manif.Version.ShouldBe("2026-01-01");
        manif.Format.ShouldBe("xml");
        manif.Fragment.ShouldBe("sec_1");
        manif.ToWorkUri().FormatUri().ShouldBe("/akn/eu/directive/sub/ep/2025-05-01/42");
        manif.FormatUri().ShouldBe("/akn/eu/directive/sub/ep/2025-05-01/42/eng@2026-01-01.xml~sec_1");
    }
    [TestCase("http://example.com/akn/us/act/2024/1")]
    [TestCase("file:///etc/passwd")]
    [TestCase("/akn/us/act/../2024/1")]
    [TestCase("/akn/us/act/2024-99-99/1")]
    [TestCase("/akn/us/act/2025-02-29/1")]
    [TestCase("/akn/us/act/2024-01-15Z/1")]
    [TestCase("/akn/us/act/2024/1/en@2024")]
    [TestCase("/akn/us/act/2024/1\n")]
    [TestCase("/akn/us/act/2024/1/eng@2025.xml~sec$bad")]
    [TestCase("/akn/us/act/2024/1/eng@2025.xml~../x")]
    public void FrbrUri_RejectsInvalidOrExternalUris(string input)
    {
        FrbrUri.TryParse(input, out _).ShouldBeFalse();
    }

    [Test]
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
        doc.IsValid.ShouldBeTrue(string.Join("; ", doc.Diagnostics));
        doc.DocumentType.ShouldBe("act");
        doc.Amendments.Count.ShouldBe(2);
        doc.EvaluateAsOf(new DateOnly(2025, 12, 31))["sec_1"].ShouldBe("The agency may publish records.");
        doc.EvaluateAsOf(new DateOnly(2026, 1, 1))["sec_1"].ShouldBe("The agency shall publish records.");
    }

    [Test]
    public void AkomaNtosoRedliner_PreservesUntouchedBytesAndRejectsDuplicateTargets()
    {
        const string input = "<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep comment --><akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"sec_1\"><content><p eId=\"p_1\">Old text</p></content></section><section eId=\"sec_2\" keep='yes'/></body></act></akomaNtoso>";
        string patched = AkomaNtosoRedliner.ApplyAmendmentsToString(
            input,
            [new AkomaNtosoAmendmentEdit("p_1", "chg_1", TemporalAmendmentKind.Substitution, "Old", "New & Improved", new DateOnly(2026, 6, 1))]);

        patched.ShouldStartWith("<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep comment -->",Shouldly.Case.Sensitive);
        patched.ShouldContain("keep='yes'",Shouldly.Case.Sensitive);
        patched.ShouldContain("status=\"amended\"",Shouldly.Case.Sensitive);
        patched.ShouldContain("<del eId=\"chg_1_del\" period=\"#2026-06-01\">Old</del>",Shouldly.Case.Sensitive);
        patched.ShouldContain("<ins eId=\"chg_1_ins\" period=\"#2026-06-01\">New &amp; Improved</ins>",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => AkomaNtosoRedliner.ApplyAmendments(
            Encoding.UTF8.GetBytes(input),
            [
                new AkomaNtosoAmendmentEdit("p_1", "c1", TemporalAmendmentKind.Insertion, null, "A"),
                new AkomaNtosoAmendmentEdit("p_1", "c2", TemporalAmendmentKind.Insertion, null, "B"),
            ]));
    }

    [Test]
    public void LegalDocML_RefusesDtdAndXxe()
    {
        const string xxe = "<!DOCTYPE akomaNtoso [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><akomaNtoso>&e;</akomaNtoso>";
        AkomaNtosoDocument doc = AkomaNtosoDocument.Parse(xxe);
        doc.IsValid.ShouldBeFalse();
        doc.Diagnostics.Any(d => string.Equals(d.Code, "AKN-DTD-PROHIBITED", StringComparison.Ordinal)).ShouldBeTrue();
        Should.Throw<Exception>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(xxe), new AkomaNtosoAmendmentEdit("p_1", "c1", TemporalAmendmentKind.Repeal, null, null)));
        const string aknDupEid = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"dup\"/><section eId=\"dup\"/></body></act></akomaNtoso>";
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(aknDupEid), new AkomaNtosoAmendmentEdit("dup", "c1", TemporalAmendmentKind.Repeal, null, null)));
        const string aknValid = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"s1\"><content><p eId=\"p1\">ok</p></content></section></body></act></akomaNtoso>";
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(aknValid), new AkomaNtosoAmendmentEdit("p1", "c1", TemporalAmendmentKind.Insertion, null, "bad\x01text")));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => AkomaNtosoRedliner.ApplyAmendment(Encoding.UTF8.GetBytes(aknValid), new AkomaNtosoAmendmentEdit("p1", "bad\x01id", TemporalAmendmentKind.Insertion, null, "ok")));
    }

    [Test]
    public void AkomaNtosoRedliner_AutoEscapesAndResistsInjection()
    {
        const string input = "<akomaNtoso xmlns=\"http://docs.oasis-open.org/legaldocml/ns/akn/3.0\"><act><body><section eId=\"s1\"><content><p eId=\"p1\">old</p></content></section></body></act></akomaNtoso>";
        string patched = AkomaNtosoRedliner.ApplyAmendmentsToString(
            input,
            [new AkomaNtosoAmendmentEdit("p1", "c\"<>&1", TemporalAmendmentKind.Substitution, "", "new <tag attr=\"x\"/> & 'y'")]);

        patched.ShouldContain("<del eId=\"c&quot;&lt;&gt;&amp;1_del\"></del>",Shouldly.Case.Sensitive);
        patched.ShouldContain("<ins eId=\"c&quot;&lt;&gt;&amp;1_ins\">new &lt;tag attr=\"x\"/&gt; &amp; 'y'</ins>",Shouldly.Case.Sensitive);
        AkomaNtosoDocument reparsed = AkomaNtosoDocument.Parse(patched);
        reparsed.IsValid.ShouldBeTrue(string.Join("; ", reparsed.Diagnostics));
    }
}
