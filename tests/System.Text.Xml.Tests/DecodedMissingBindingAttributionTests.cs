using System.Reflection;
using System.Text;
using System.Text.Xml.Experimental.Reader;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class DecodedMissingBindingAttributionTests
{
    private static readonly Type Matrix = Assembly.Load("XmlConformance").GetType("XmlConformance.EditionMatrix", true)!;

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

    [Theory]
    [MemberData(nameof(MissingBindings))]
    public void Nine_direct_missing_bindings_are_WFC_rejections(string xml)
    {
        Assert.Equal("pass", Evaluate(xml, "not-wf"));
        Assert.Equal("fail", Evaluate(xml, "valid"));
        Assert.Equal("fail", Evaluate(xml, "invalid"));
    }

    [Theory]
    [InlineData("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r>&missing;</r>")]
    [InlineData("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r a='&missing;'/>")]
    [InlineData("<!DOCTYPE r [<!ENTITY % p ''>%p;<!ATTLIST r a CDATA '&missing;'>]><r/>")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '&missing;'>]><r/>")]
    public void PE_history_and_bypassed_entity_values_do_not_become_negative_passes(string xml)
        => Assert.NotEqual("pass", Evaluate(xml, "not-wf"));

    [Fact]
    public void Direct_default_requires_prior_declaration_not_final_history()
    {
        // Later bindings/PE references cannot repair the direct declaration-order WFC.
        Assert.Equal("pass", Evaluate("<!DOCTYPE r [<!ATTLIST r a CDATA '&missing;'><!ENTITY missing 'ok'><!ENTITY % p ''>%p;]><r/>", "not-wf"));
        Assert.Equal("fail", Evaluate("<!DOCTYPE r [<!ENTITY found 'ok'><!ATTLIST r a CDATA '&found;'>]><r/>", "not-wf"));
    }

    [Theory]
    [InlineData("<!DOCTYPE r [<!ENTITY e '&missing;'>]><r>&e;</r>")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '&missing;'>]><r a='&e;'/>")]
    public void General_entity_expansion_without_PE_history_has_the_same_evidence(string xml)
        => Assert.Equal("pass", Evaluate(xml, "not-wf"));

    [Theory]
    [InlineData("")]
    [InlineData("<!ENTITY % p ''>%p;")]
    [InlineData("<!ENTITY missing 'ok'>")]
    [InlineData("<!ENTITY % p ''>%p;<!ENTITY missing 'ok'>")]
    public void Indirect_default_without_final_history_stays_unverified(string later)
    {
        string xml = "<!DOCTYPE r [<!ENTITY e '&missing;'><!ATTLIST r a CDATA '&e;'>" + later + "]><r/>";
        foreach (string kind in new[] { "not-wf", "valid", "invalid" })
            Assert.Equal("unverified", Evaluate(xml, kind));
        using var reader = new CandidateXmlReader(new StringReader(xml), allowDtd: true);
        var failure = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
        Assert.True(failure.IsInGeneralEntityReplacement);
        Assert.False(failure.UnresolvedReference!.HasParameterEntityReferences);
        Assert.Null(reader.Dtd);
    }

    [Theory]
    [InlineData("<r>&e;</r>")]
    [InlineData("<r a='&e;'/>")]
    public void After_publication_indirect_references_use_completed_PE_history(string root)
    {
        string prefix = "<!DOCTYPE r [<!ENTITY e '&missing;'>";
        Assert.Equal("pass", Evaluate(prefix + "]>" + root, "not-wf"));
        Assert.Equal("unverified", Evaluate(prefix + "<!ENTITY % p ''>%p;]>" + root, "not-wf"));
        Assert.Equal("fail", Evaluate(prefix + "<!ENTITY missing 'ok'>]>" + root, "not-wf"));
    }

    [Fact]
    public void Earlier_unresolved_observation_is_not_erased_by_a_later_syntax_error()
        => Assert.Equal("unverified", Evaluate("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r>&missing;</wrong>", "not-wf"));

    [Fact]
    public void External_denial_stays_policy_excluded()
        => Assert.Equal("policy-excluded", Evaluate("<!DOCTYPE r SYSTEM 'blocked'><r>&missing;</r>", "not-wf"));

    [Fact]
    public void Structured_predicate_fails_closed_on_each_missing_fact()
    {
        var reference = new UnresolvedEntityReference("arbitrary", EntityReferenceContext.Content, default, false, false, false);
        Assert.False(Classify(reference, replacement: null));
        Assert.Null(new ParserFailure(ParserErrorCode.MalformedSubset, "synthetic", default,
            unresolvedReference: reference).IsInGeneralEntityReplacement);
        Assert.True(Classify(reference));
        Assert.False(Classify(reference, prior: true));
        Assert.False(Classify(reference, external: null));
        Assert.False(Classify(reference, external: true));
        Assert.False(Classify(reference, code: ParserErrorCode.ExternalResource));
        Assert.False(Classify(reference, code: (ParserErrorCode)int.MaxValue));
        Assert.False(Classify(null));
        Assert.False(Classify(reference with { HasParameterEntityReferences = true }));
        Assert.False(Classify(reference with { IsInParameterEntity = true }));
        Assert.False(Classify(reference with { IsInParameterEntityExpansion = true }));
        Assert.False(Classify(reference with { Context = EntityReferenceContext.EntityValue }));
        Assert.True(Classify(reference, replacement: true));
        var directDefault = reference with { Context = EntityReferenceContext.AttributeDefault };
        Assert.True(Classify(directDefault));
        Assert.False(Classify(directDefault, replacement: true));
        Assert.False(Classify(directDefault, replacement: null));
    }

    private static bool Classify(UnresolvedEntityReference? reference, bool prior = false,
        bool? external = false, ParserErrorCode code = ParserErrorCode.MalformedSubset, bool? replacement = false)
        => (bool)Matrix.GetMethod("IsMissingBindingWfc", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object?[] { new ParserFailure(code, "not an attribution oracle", default,
                unresolvedReference: reference, isInGeneralEntityReplacement: replacement), prior, external })!;

    private static string Evaluate(string xml, string kind)
        => (((string Status, string Reason))Matrix.GetMethod("EvaluateDecoded", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { Encoding.UTF8.GetBytes(xml), kind, false })!).Status;
}
