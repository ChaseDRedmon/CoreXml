using XmlConformance;
using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DecodedMissingBindingAttributionTests
{
    public static IEnumerable<object[]> MissingBindings()
    {
        foreach (string declaration in new[] { "", "<?xml version='1.0' standalone='no'?>", "<?xml version='1.0' standalone='yes'?>" })
        foreach (string document in new[]
        {
            "<r>&missing;</r>",
            "<r a='&missing;'/>",
            "<!DOCTYPE r [<!ATTLIST r a CDATA '&missing;'>]><r/>"
        }) yield return new object[] { declaration + document };
    }
    [TestCaseSource(nameof(MissingBindings))]
    public void Nine_direct_missing_bindings_are_WFC_rejections(string xml)
    {
        Evaluate(xml, "not-wf").ShouldBe("pass");
        Evaluate(xml, "valid").ShouldBe("fail");
        Evaluate(xml, "invalid").ShouldBe("fail");
    }
    [TestCase("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r>&missing;</r>")]
    [TestCase("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r a='&missing;'/>")]
    [TestCase("<!DOCTYPE r [<!ENTITY % p ''>%p;<!ATTLIST r a CDATA '&missing;'>]><r/>")]
    [TestCase("<!DOCTYPE r [<!ENTITY e '&missing;'>]><r/>")]
    public void PE_history_and_bypassed_entity_values_do_not_become_negative_passes(string xml)
        => string.Equals("pass", Evaluate(xml, "not-wf"), StringComparison.Ordinal).ShouldBeFalse();

    [Test]
    public void Direct_default_requires_prior_declaration_not_final_history()
    {
        // Later bindings/PE references cannot repair the direct declaration-order WFC.
        Evaluate("<!DOCTYPE r [<!ATTLIST r a CDATA '&missing;'><!ENTITY missing 'ok'><!ENTITY % p ''>%p;]><r/>", "not-wf").ShouldBe("pass");
        Evaluate("<!DOCTYPE r [<!ENTITY found 'ok'><!ATTLIST r a CDATA '&found;'>]><r/>", "not-wf").ShouldBe("fail");
    }
    [TestCase("<!DOCTYPE r [<!ENTITY e '&missing;'>]><r>&e;</r>")]
    [TestCase("<!DOCTYPE r [<!ENTITY e '&missing;'>]><r a='&e;'/>")]
    public void General_entity_expansion_without_PE_history_has_the_same_evidence(string xml)
        => Evaluate(xml, "not-wf").ShouldBe("pass");
    [TestCase("")]
    [TestCase("<!ENTITY % p ''>%p;")]
    [TestCase("<!ENTITY missing 'ok'>")]
    [TestCase("<!ENTITY % p ''>%p;<!ENTITY missing 'ok'>")]
    public void Indirect_default_without_final_history_stays_unverified(string later)
    {
        string xml = "<!DOCTYPE r [<!ENTITY e '&missing;'><!ATTLIST r a CDATA '&e;'>" + later + "]><r/>";
        foreach (string kind in new[] { "not-wf", "valid", "invalid" })
            Evaluate(xml, kind).ShouldBe("unverified");
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: true, historicalExperimentalSemantics: true);
        var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
        failure.IsInGeneralEntityReplacement.ShouldBe(true);
        failure.UnresolvedReference!.HasParameterEntityReferences.ShouldBeFalse();
        reader.Dtd.ShouldBeNull();
    }
    [TestCase("<r>&e;</r>")]
    [TestCase("<r a='&e;'/>")]
    public void After_publication_indirect_references_use_completed_PE_history(string root)
    {
        string prefix = "<!DOCTYPE r [<!ENTITY e '&missing;'>";
        Evaluate(prefix + "]>" + root, "not-wf").ShouldBe("pass");
        Evaluate(prefix + "<!ENTITY % p ''>%p;]>" + root, "not-wf").ShouldBe("unverified");
        Evaluate(prefix + "<!ENTITY missing 'ok'>]>" + root, "not-wf").ShouldBe("fail");
    }

    [Test]
    public void Earlier_unresolved_observation_is_not_erased_by_a_later_syntax_error()
        => Evaluate("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r>&missing;</wrong>", "not-wf").ShouldBe("unverified");

    [Test]
    public void External_denial_stays_policy_excluded()
        => Evaluate("<!DOCTYPE r SYSTEM 'blocked'><r>&missing;</r>", "not-wf").ShouldBe("policy-excluded");

    [Test]
    public void Structured_predicate_fails_closed_on_each_missing_fact()
    {
        var reference = new UnresolvedEntityReference("arbitrary", EntityReferenceContext.Content, default, false, false, false);
        Classify(reference, replacement: null).ShouldBeFalse();
        new ParserFailure(ParserErrorCode.MalformedSubset, "synthetic", default,
            unresolvedReference: reference).IsInGeneralEntityReplacement.ShouldBeNull();
        Classify(reference).ShouldBeTrue();
        Classify(reference, prior: true).ShouldBeFalse();
        Classify(reference, external: null).ShouldBeFalse();
        Classify(reference, external: true).ShouldBeFalse();
        Classify(reference, code: ParserErrorCode.ExternalResource).ShouldBeFalse();
        Classify(reference, code: (ParserErrorCode)int.MaxValue).ShouldBeFalse();
        Classify(null).ShouldBeFalse();
        Classify(reference with { HasParameterEntityReferences = true }).ShouldBeFalse();
        Classify(reference with { IsInParameterEntity = true }).ShouldBeFalse();
        Classify(reference with { IsInParameterEntityExpansion = true }).ShouldBeFalse();
        Classify(reference with { Context = EntityReferenceContext.EntityValue }).ShouldBeFalse();
        Classify(reference, replacement: true).ShouldBeTrue();
        var directDefault = reference with { Context = EntityReferenceContext.AttributeDefault };
        Classify(directDefault).ShouldBeTrue();
        Classify(directDefault, replacement: true).ShouldBeFalse();
        Classify(directDefault, replacement: null).ShouldBeFalse();
    }

    private static bool Classify(UnresolvedEntityReference? reference, bool prior = false,
        bool? external = false, ParserErrorCode code = ParserErrorCode.MalformedSubset, bool? replacement = false)
        => EditionMatrix.IsMissingBindingWfc(new ParserFailure(code, "not an attribution oracle", default,
            unresolvedReference: reference, isInGeneralEntityReplacement: replacement), prior, external);

    private static string Evaluate(string xml, string kind)
        => EditionMatrix.EvaluateDecoded(Encoding.UTF8.GetBytes(xml), kind, xml11: false).Status;
}
