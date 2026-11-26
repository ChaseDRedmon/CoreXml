using System.Text;
using System.Text.Xml.Experimental.Reader;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class EditionMatrixXml11TextEntityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Text_entities_are_an_independent_opt_in(bool attributes, bool groups)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [<!ELEMENT r " +
            (groups ? "(#PCDATA)" : "ANY") + "><!ENTITY e 'text&#37;'>" +
            (attributes ? "<!ATTLIST r a CDATA #IMPLIED>" : "") + "]><r>&e;</r>");
        Assert.Equal("policy-excluded", EditionMatrix.EvaluateDecoded(xml, "valid", xml11: true,
            simpleAttributes: attributes, contentModels: groups).Status);
        Assert.Equal("pass", EditionMatrix.EvaluateDecoded(xml, "valid", xml11: true,
            simpleAttributes: attributes, contentModels: groups, textEntities: true).Status);
    }

    [Theory]
    [InlineData("<!ENTITY e SYSTEM 'urn:denied'>")]
    [InlineData("<!ENTITY % p 'text'>")]
    [InlineData("<!ENTITY e '&other;'>")]
    [InlineData("<!ENTITY e '&#60;'>")]
    public void Denied_features_never_receive_negative_syntax_credit(string declaration)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [" + declaration + "]><r/>");
        Assert.Equal("policy-excluded", EditionMatrix.EvaluateDecoded(xml, "not-wf", xml11: true,
            textEntities: true).Status);
    }

    [Theory]
    [InlineData("%p;", "policy-excluded")]
    [InlineData("%", "pass")]
    public void Denied_parameter_references_differ_from_malformed_literal_percent(string value, string expected)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [<!ENTITY e '" + value + "'>]><r/>");
        Assert.Equal(expected, EditionMatrix.EvaluateDecoded(xml, "not-wf", xml11: true,
            textEntities: true).Status);
    }

    [Fact]
    public void Preloaded_unchecked_frames_are_denied_only_in_text_entity_mode()
    {
        foreach (bool textEntities in new[] { false, true })
        {
            using var input = new ParserInput(new StringReader(""), xml11: true);
            input.PushEntity(new EntityDefinition("fragment", true, "<!ELEMENT r ANY>"));
            var lexer = new InternalSubsetReader(input, xml11ElementDeclarations: true,
                xml11TextEntities: textEntities);
            if (textEntities)
                Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() => lexer.ReadModel()).Code);
            else
                Assert.True(lexer.ReadModel().Elements.ContainsKey("r"));
        }
    }

    [Theory]
    [InlineData(1024, "pass")]
    [InlineData(1025, "policy-excluded")]
    public void Replacement_cap_is_policy_not_syntax(int length, string expected)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [<!ENTITY e '" +
            new string('x', length) + "'>]><r>&e;</r>");
        Assert.Equal(expected, EditionMatrix.EvaluateDecoded(xml, "valid", xml11: true,
            textEntities: true).Status);
    }
}
